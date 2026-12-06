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

        public static DataTable GetData(string tableName, string? whereClause = "")
        {
            if (string.IsNullOrWhiteSpace(tableName) || !AllowedTables.Contains(tableName))
                throw new ArgumentException("Table name is not allowed.", nameof(tableName));
            if (!string.IsNullOrWhiteSpace(whereClause))
                throw new ArgumentException("Ad-hoc where clauses are not supported.", nameof(whereClause));

            DataTable dt = new DataTable();

            using (SqlConnection con = new SqlConnection(SqlServerConfig.GetConnectionString()))
            {
                string safeTable = tableName.Replace("]", "]]");
                string query = $"SELECT * FROM [{safeTable}]";

                if (!string.IsNullOrWhiteSpace(whereClause))
                {
                    query += " " + whereClause.Trim();
                }

                using (SqlCommand cmd = new SqlCommand(query, con))
                using (SqlDataAdapter adapter = new SqlDataAdapter(cmd))
                {
                    adapter.Fill(dt);
                }
            }

            return dt;
        }

        public static int ExecuteNonQuery(string query, params SqlParameter[] parameters)
        {
            using (SqlConnection con = new SqlConnection(SqlServerConfig.GetConnectionString()))
            {
                con.Open();
                using (SqlCommand cmd = new SqlCommand(query, con))
                {
                    if (parameters != null && parameters.Length > 0)
                    {
                        cmd.Parameters.AddRange(parameters);
                    }

                    return cmd.ExecuteNonQuery();
                }
            }
        }

        public static void ExecuteInTransaction(Action<SqlConnection, SqlTransaction> work)
        {
            using (SqlConnection con = new SqlConnection(SqlServerConfig.GetConnectionString()))
            {
                con.Open();
                using (SqlTransaction tx = con.BeginTransaction())
                {
                    try
                    {
                        work(con, tx);
                        tx.Commit();
                    }
                    catch
                    {
                        tx.Rollback();
                        throw;
                    }
                }
            }
        }

        public static async Task<DataTable> GetDataAsync(
            string tableName,
            string? whereClause = "",
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(tableName) || !AllowedTables.Contains(tableName))
                throw new ArgumentException("Table name is not allowed.", nameof(tableName));
            if (!string.IsNullOrWhiteSpace(whereClause))
                throw new ArgumentException("Ad-hoc where clauses are not supported.", nameof(whereClause));

            var data = new DataTable();
            await using var connection = new SqlConnection(SqlServerConfig.GetConnectionString());
            await connection.OpenAsync(cancellationToken);
            await using var command = new SqlCommand($"SELECT * FROM [{tableName}]", connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            for (int columnIndex = 0; columnIndex < reader.FieldCount; columnIndex++)
                data.Columns.Add(reader.GetName(columnIndex), reader.GetFieldType(columnIndex));

            while (await reader.ReadAsync(cancellationToken))
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                data.Rows.Add(values);
            }

            return data;
        }

        public static async Task<T> ExecuteInTransactionAsync<T>(
            Func<SqlConnection, SqlTransaction, CancellationToken, Task<T>> work,
            CancellationToken cancellationToken = default)
        {
            await using var connection = new SqlConnection(SqlServerConfig.GetConnectionString());
            await connection.OpenAsync(cancellationToken);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
            try
            {
                T result = await work(connection, transaction, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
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
            CancellationToken cancellationToken = default,
            params SqlParameter[] parameters)
        {
            await using var command = new SqlCommand(query, connection, transaction);
            if (parameters.Length > 0)
                command.Parameters.AddRange(parameters);
            return await command.ExecuteNonQueryAsync(cancellationToken);
        }

        public static async Task<object?> ExecuteScalarAsync(
            SqlConnection connection,
            SqlTransaction transaction,
            string query,
            CancellationToken cancellationToken = default,
            params SqlParameter[] parameters)
        {
            await using var command = new SqlCommand(query, connection, transaction);
            if (parameters.Length > 0)
                command.Parameters.AddRange(parameters);
            return await command.ExecuteScalarAsync(cancellationToken);
        }

        public static int ExecuteNonQuery(
            SqlConnection con,
            SqlTransaction tx,
            string query,
            params SqlParameter[] parameters)
        {
            using (SqlCommand cmd = new SqlCommand(query, con, tx))
            {
                if (parameters != null && parameters.Length > 0)
                {
                    cmd.Parameters.AddRange(parameters);
                }

                return cmd.ExecuteNonQuery();
            }
        }
    }
}
