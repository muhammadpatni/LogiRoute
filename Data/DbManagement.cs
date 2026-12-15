using LogiRoute.Config;
using Microsoft.Data.SqlClient;
using System.Data;

namespace LogiRoute.Data
{
    public static class DbManagement
    {
        private static readonly HashSet<string> AllowedTables = new(StringComparer.OrdinalIgnoreCase)
        {
            "Containers", "Warehouses", "Products", "Companies", "WarehouseProducts",
            "WarehouseCompanyAllocation", "WarehouseRoads"
        };


        public static async Task<DataTable> GetDataAsync(
            string tableName,
            string? whereClause = ""
           )
        {
            if (string.IsNullOrWhiteSpace(tableName) || !AllowedTables.Contains(tableName))
                throw new ArgumentException("Table name is not allowed.", nameof(tableName));
            if (!string.IsNullOrWhiteSpace(whereClause))
                throw new ArgumentException("Ad-hoc where clauses are not supported.", nameof(whereClause));

            var data = new DataTable();
            await using var connection = new SqlConnection(SqlServerConfig.GetConnectionString());
            await connection.OpenAsync();
            await using var command = new SqlCommand($"SELECT * FROM [{tableName}]", connection);
            await using var reader = await command.ExecuteReaderAsync();
            for (int columnIndex = 0; columnIndex < reader.FieldCount; columnIndex++)
                data.Columns.Add(reader.GetName(columnIndex), reader.GetFieldType(columnIndex));

            while (await reader.ReadAsync())
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                data.Rows.Add(values);
            }

            return data;
        }

        public static async Task<T> ExecuteInTransactionAsync<T>(Func<SqlConnection, SqlTransaction, Task<T>> work)
        {
            await using var connection = new SqlConnection(SqlServerConfig.GetConnectionString());
            await connection.OpenAsync();
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
            try
            {
                T result = await work(connection, transaction);
                await transaction.CommitAsync();
                return result;
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        public static async Task<int> ExecuteNonQueryAsync(
            SqlConnection connection,
            SqlTransaction transaction,
            string query,
                    params SqlParameter[] parameters)
        {
            await using var command = new SqlCommand(query, connection, transaction);
            if (parameters.Length > 0)
                command.Parameters.AddRange(parameters);
            return await command.ExecuteNonQueryAsync();
        }

        public static async Task<object?> ExecuteScalarAsync(
            SqlConnection connection,
            SqlTransaction transaction,
            string query,
            params SqlParameter[] parameters)
        {
            await using var command = new SqlCommand(query, connection, transaction);
            if (parameters.Length > 0)
                command.Parameters.AddRange(parameters);
            return await command.ExecuteScalarAsync(    );
        }

       
    }
}
