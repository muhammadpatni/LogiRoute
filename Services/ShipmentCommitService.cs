using LogiRoute.Data;
using LogiRoute.Models;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Diagnostics;

namespace LogiRoute.Services
{
    public sealed record ShipmentCommitResult(long ExecutionMilliseconds, bool AlreadyCommitted);

    public class ShipmentCommitService
    {
        public async Task<ShipmentCommitResult> CommitToDatabaseAsync(
            OptimizationResult request,
            CancellationToken cancellationToken)
        {
            if (!Guid.TryParse(request.ShipmentID, out Guid shipmentId))
                throw new ArgumentException("A valid ShipmentID is required for an idempotent commit.", nameof(request));
            if (request.WarehouseAllocations == null || request.Relocations == null)
                throw new ArgumentException("Warehouse allocations and relocations are required.", nameof(request));
            if (request.WarehouseAllocations.GroupBy(x => x.ProductID).Any(group => group.Count() > 1))
                throw new ArgumentException("A product cannot be allocated to more than one warehouse in a shipment.", nameof(request));

            var stopwatch = Stopwatch.StartNew();
            bool alreadyCommitted = await DbManagement.ExecuteInTransactionAsync(
                async (connection, transaction, token) =>
                {
                    object? lockResult = await DbManagement.ExecuteScalarAsync(
                        connection,
                        transaction,
                        "EXEC @Result = sys.sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000; SELECT @Result;",
                        token,
                        new SqlParameter("@Result", SqlDbType.Int) { Direction = ParameterDirection.Output },
                        new SqlParameter("@Resource", SqlDbType.NVarChar, 255) { Value = "LogiRouteCommitSchema" });
                    if (Convert.ToInt32(lockResult) < 0)
                        throw new InvalidOperationException("Could not acquire the database commit lock.");

                    await DbManagement.ExecuteNonQueryAsync(
                        connection,
                        transaction,
                        @"IF OBJECT_ID(N'[dbo].[LogiRouteCommit]', N'U') IS NULL
                          BEGIN
                              CREATE TABLE [dbo].[LogiRouteCommit]
                              (
                                  [ShipmentID] uniqueidentifier NOT NULL CONSTRAINT [PK_LogiRouteCommit] PRIMARY KEY,
                                  [CommittedAtUtc] datetime2(7) NOT NULL CONSTRAINT [DF_LogiRouteCommit_CommittedAtUtc] DEFAULT SYSUTCDATETIME()
                              );
                          END",
                        token);

                    object? priorCommit = await DbManagement.ExecuteScalarAsync(
                        connection,
                        transaction,
                        "SELECT 1 FROM [dbo].[LogiRouteCommit] WHERE [ShipmentID] = @ShipmentID",
                        token,
                        new SqlParameter("@ShipmentID", SqlDbType.UniqueIdentifier) { Value = shipmentId });
                    if (priorCommit != null && priorCommit != DBNull.Value)
                        return true;

                    foreach (var relocation in request.Relocations)
                    {
                        if (relocation.Quantity <= 0 || relocation.SourceWarehouseID == relocation.DestinationWarehouseID)
                            throw new ArgumentException("Relocations must have a positive quantity and distinct source and destination.", nameof(request));

                        int sourceRows = await DbManagement.ExecuteNonQueryAsync(
                            connection,
                            transaction,
                            @"UPDATE [WarehouseProducts]
                              SET Quantity = Quantity - @Qty
                              WHERE WarehouseID = @SourceWarehouseID AND ProductID = @ProductID
                                AND CompanyID = @CompanyID AND Quantity > @Qty",
                            token,
                            new SqlParameter("@Qty", SqlDbType.Int) { Value = relocation.Quantity },
                            new SqlParameter("@SourceWarehouseID", SqlDbType.Int) { Value = relocation.SourceWarehouseID },
                            new SqlParameter("@ProductID", SqlDbType.Int) { Value = relocation.ProductID },
                            new SqlParameter("@CompanyID", SqlDbType.Int) { Value = relocation.CompanyID });

                        if (sourceRows == 0)
                        {
                            int deletedRows = await DbManagement.ExecuteNonQueryAsync(
                                connection,
                                transaction,
                                @"DELETE FROM [WarehouseProducts]
                                  WHERE WarehouseID = @SourceWarehouseID AND ProductID = @ProductID
                                    AND CompanyID = @CompanyID AND Quantity = @Qty",
                                token,
                                new SqlParameter("@Qty", SqlDbType.Int) { Value = relocation.Quantity },
                                new SqlParameter("@SourceWarehouseID", SqlDbType.Int) { Value = relocation.SourceWarehouseID },
                                new SqlParameter("@ProductID", SqlDbType.Int) { Value = relocation.ProductID },
                                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = relocation.CompanyID });
                            if (deletedRows != 1)
                                throw new InvalidOperationException($"Source inventory is missing or insufficient for product {relocation.ProductID} at warehouse {relocation.SourceWarehouseID}.");
                        }
                        else if (sourceRows != 1)
                        {
                            throw new InvalidOperationException($"Duplicate source inventory rows exist for product {relocation.ProductID} at warehouse {relocation.SourceWarehouseID}.");
                        }

                        int destinationRows = await DbManagement.ExecuteNonQueryAsync(
                            connection,
                            transaction,
                            @"UPDATE [WarehouseProducts]
                              SET Quantity = Quantity + @Qty
                              WHERE WarehouseID = @DestinationWarehouseID AND ProductID = @ProductID AND CompanyID = @CompanyID",
                            token,
                            new SqlParameter("@Qty", SqlDbType.Int) { Value = relocation.Quantity },
                            new SqlParameter("@DestinationWarehouseID", SqlDbType.Int) { Value = relocation.DestinationWarehouseID },
                            new SqlParameter("@ProductID", SqlDbType.Int) { Value = relocation.ProductID },
                            new SqlParameter("@CompanyID", SqlDbType.Int) { Value = relocation.CompanyID });
                        if (destinationRows > 1)
                            throw new InvalidOperationException($"Duplicate destination inventory rows exist for product {relocation.ProductID} at warehouse {relocation.DestinationWarehouseID}.");

                        if (destinationRows == 0)
                        {
                            await DbManagement.ExecuteNonQueryAsync(
                                connection,
                                transaction,
                                @"INSERT INTO [WarehouseProducts] (WarehouseID, ProductID, CompanyID, Quantity)
                                  VALUES (@DestinationWarehouseID, @ProductID, @CompanyID, @Qty)",
                                token,
                                new SqlParameter("@DestinationWarehouseID", SqlDbType.Int) { Value = relocation.DestinationWarehouseID },
                                new SqlParameter("@ProductID", SqlDbType.Int) { Value = relocation.ProductID },
                                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = relocation.CompanyID },
                                new SqlParameter("@Qty", SqlDbType.Int) { Value = relocation.Quantity });
                        }
                    }

                    foreach (var allocation in request.WarehouseAllocations)
                    {
                        int destinationRows = await DbManagement.ExecuteNonQueryAsync(
                            connection,
                            transaction,
                            @"UPDATE [WarehouseProducts]
                              SET Quantity = Quantity + 1
                              WHERE WarehouseID = @WarehouseID AND ProductID = @ProductID AND CompanyID = @CompanyID",
                            token,
                            new SqlParameter("@WarehouseID", SqlDbType.Int) { Value = allocation.WarehouseID },
                            new SqlParameter("@ProductID", SqlDbType.Int) { Value = allocation.ProductID },
                            new SqlParameter("@CompanyID", SqlDbType.Int) { Value = allocation.CompanyID });
                        if (destinationRows > 1)
                            throw new InvalidOperationException($"Duplicate inventory rows exist for product {allocation.ProductID} at warehouse {allocation.WarehouseID}.");

                        if (destinationRows == 0)
                        {
                            await DbManagement.ExecuteNonQueryAsync(
                                connection,
                                transaction,
                                @"INSERT INTO [WarehouseProducts] (WarehouseID, ProductID, CompanyID, Quantity)
                                  VALUES (@WarehouseID, @ProductID, @CompanyID, 1)",
                                token,
                                new SqlParameter("@WarehouseID", SqlDbType.Int) { Value = allocation.WarehouseID },
                                new SqlParameter("@ProductID", SqlDbType.Int) { Value = allocation.ProductID },
                                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = allocation.CompanyID });
                        }
                    }

                    await DbManagement.ExecuteNonQueryAsync(
                        connection,
                        transaction,
                        "INSERT INTO [dbo].[LogiRouteCommit] ([ShipmentID]) VALUES (@ShipmentID)",
                        token,
                        new SqlParameter("@ShipmentID", SqlDbType.UniqueIdentifier) { Value = shipmentId });
                    return false;
                },
                cancellationToken);

            stopwatch.Stop();
            return new ShipmentCommitResult(stopwatch.ElapsedMilliseconds, alreadyCommitted);
        }
    }
}
