namespace LogiRoute.Config
{
    public static class SqlServerConfig
    {
        private static string? _connectionString;

        private static string? _userId;
        private static string? _password;

        public static void Configure(string? connectionString, string? userId, string? password)
        {
            _connectionString = connectionString;
            _userId = userId;
            _password = password;
        }

        public static string GetConnectionString()
        {
            if (string.IsNullOrWhiteSpace(_connectionString))
            {
                throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");
            }

            var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(_connectionString);
            if (!string.IsNullOrWhiteSpace(_userId) || !string.IsNullOrWhiteSpace(_password))
            {
                if (string.IsNullOrWhiteSpace(_userId) || string.IsNullOrWhiteSpace(_password))
                {
                    throw new InvalidOperationException("Both SqlServer:UserId and SqlServer:Password must be configured.");
                }

                builder.UserID = _userId;
                builder.Password = _password;
            }

            if (!builder.IntegratedSecurity && builder.Authentication == Microsoft.Data.SqlClient.SqlAuthenticationMethod.NotSpecified &&
                (string.IsNullOrWhiteSpace(builder.UserID) || string.IsNullOrWhiteSpace(builder.Password)))
            {
                throw new InvalidOperationException("Configure SQL credentials in User Secrets or environment variables.");
            }

            return builder.ConnectionString;
        }
    }
}
