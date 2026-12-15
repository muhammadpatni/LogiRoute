using LogiRoute.Data;
using LogiRoute.Models;
using System.Data;

namespace LogiRoute.Services
{
    public class WarehouseDataService
    {
        public async Task<List<Dictionary<string, object?>>> GetTableRowsAsync(
            string tableName,
            string? whereClause)
        {
            DataTable dt = await DbManagement.GetDataAsync(tableName, whereClause);

            return dt.AsEnumerable()
                .Select(row => dt.Columns.Cast<DataColumn>()
                    .ToDictionary(
                        col => col.ColumnName,
                        col => row[col] == DBNull.Value ? null : row[col]
                    ))
                .ToList();
        }

        public async Task<List<Truck>> LoadAllTrucksAsync()
        {
            DataTable containerTable = await DbManagement.GetDataAsync("Containers");
            return containerTable.AsEnumerable()
                .Select(row => new Truck
                {
                    TruckID = Convert.ToInt32(GetColumnValue(row, "ContainerID", "TruckID", "ContainerId")),
                    TruckName = Convert.ToString(GetColumnValue(row, "ContainerName", "ContainerType", "Name")) ?? "Container",
                    MaxWeight = Convert.ToInt32(GetColumnValue(row, "MaxWeight")),
                    MaxVolume = Convert.ToInt32(GetColumnValue(row, "MaxVolume"))
                })
                .ToList();
        }

        public async Task<List<Product>> LoadAllProductsAsync()
        {
            DataTable productTable = await DbManagement.GetDataAsync("Products");

            return productTable.AsEnumerable()
                .Select(row => new Product
                {
                    ProductID = Convert.ToInt32(row["ProductID"]),
                    CompanyID = Convert.ToInt32(row["CompanyID"]),
                    ProductName = Convert.ToString(row["ProductName"]) ?? string.Empty,
                    Value = Convert.ToDecimal(row["Price"]),
                    Weight = Convert.ToInt32(row["Weight"]),
                    Volume = Convert.ToInt32(row["Volume"]),
                    IsMandatory = HasColumn(productTable, "IsMandatory") && row["IsMandatory"] != DBNull.Value && Convert.ToBoolean(row["IsMandatory"])
                })
                .ToList();
        }

        public async Task<List<Warehouse>> LoadAllWarehousesAsync()
        {
            DataTable whTable = await DbManagement.GetDataAsync("Warehouses");

            return whTable.AsEnumerable()
                .Select(row => new Warehouse
                {
                    WarehouseID = Convert.ToInt32(row["WarehouseID"]),
                    WarehouseName = Convert.ToString(row["WarehouseName"]) ?? string.Empty,
                    MaxWeight = Convert.ToInt32(row["MaxWeight"]),
                    MaxVolume = Convert.ToInt32(row["MaxVolume"])
                })
                .ToList();
        }

        public async Task<List<WarehouseInventory>> LoadWarehouseInventoryAsync(
            HashSet<int>? selectedWarehouseIDs
            )
        {
            DataTable inventoryTable = await DbManagement.GetDataAsync("WarehouseProducts");

            return inventoryTable.AsEnumerable()
                .Select(row => new WarehouseInventory
                {
                    WarehouseID = Convert.ToInt32(row["WarehouseID"]),
                    ProductID = Convert.ToInt32(row["ProductID"]),
                    CompanyID = Convert.ToInt32(row["CompanyID"]),
                    Quantity = Convert.ToInt32(row["Quantity"])
                })
                .Where(x => selectedWarehouseIDs == null || selectedWarehouseIDs.Contains(x.WarehouseID))
                .ToList();
        }

        public async Task<List<WarehouseCompanyAllocation>> LoadCompanyAllocationsAsync(
            HashSet<int>? selectedWarehouseIDs
           )
        {
            DataTable allocationTable = await DbManagement.GetDataAsync("WarehouseCompanyAllocation");

            return allocationTable.AsEnumerable()
                .Select(row => new WarehouseCompanyAllocation
                {
                    WarehouseID = Convert.ToInt32(row["WarehouseID"]),
                    CompanyID = Convert.ToInt32(row["CompanyID"]),
                    WeightAllocation = Convert.ToInt32(row["AllocatedWeight"]),
                    VolumeAllocation = Convert.ToInt32(row["AllocatedVolume"])
                })
                .Where(x => selectedWarehouseIDs == null || selectedWarehouseIDs.Contains(x.WarehouseID))
                .ToList();
        }

        public async Task<List<RoadEdge>> LoadRoadEdgesAsync()
        {
            DataTable roadsTable = await DbManagement.GetDataAsync("WarehouseRoads");

            return roadsTable.AsEnumerable()
                .Select(row => new RoadEdge
                {
                    RoadID = HasColumn(roadsTable, "RoadID") && row["RoadID"] != DBNull.Value
                        ? Convert.ToString(row["RoadID"]) ?? string.Empty : string.Empty,
                    FromWarehouseID = Convert.ToInt32(row["FromWarehouseID"]),
                    ToWarehouseID = Convert.ToInt32(row["ToWarehouseID"]),
                    DistanceKM = Convert.ToDouble(row["DistanceKM"]),
                    IsOneWay = HasColumn(roadsTable, "IsOneWay") && row["IsOneWay"] != DBNull.Value
                        ? Convert.ToBoolean(row["IsOneWay"])
                        : HasColumn(roadsTable, "OneWay") && row["OneWay"] != DBNull.Value && Convert.ToBoolean(row["OneWay"])
                })
                .ToList();
        }

        private static bool HasColumn(DataTable table, string columnName) =>
            table.Columns.Contains(columnName);

        private static object GetColumnValue(DataRow row, params string[] possibleColumns)
        {
            foreach (string column in possibleColumns)
            {
                if (row.Table.Columns.Contains(column) && row[column] != DBNull.Value)
                    return row[column];
            }

            throw new ArgumentException($"A required database column is missing: {string.Join(" or ", possibleColumns)}.");
        }
    }
}
