using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;

namespace CafeServer.DAL
{
    public static class DatabaseHelper
    {
        private const string DefaultConnectionString = @"Server=.;Database=CAFE;Integrated Security=True;TrustServerCertificate=True;";

        public static string ConnectionString = ResolveInitialConnectionString();

        private static string ResolveInitialConnectionString()
        {
            string envConn = Environment.GetEnvironmentVariable("CAFE_DB_CONNECTION");
            if (!string.IsNullOrWhiteSpace(envConn))
                return envConn.Trim();

            string cfgConn = ConfigurationManager.AppSettings["CafeDbConnection"];
            if (!string.IsNullOrWhiteSpace(cfgConn))
                return cfgConn.Trim();

            return DefaultConnectionString;
        }

        public static bool EnsureWorkingConnection(out string dataSource, out string errorMessage)
        {
            dataSource = "";
            errorMessage = "";

            string envConn = Environment.GetEnvironmentVariable("CAFE_DB_CONNECTION");
            if (!string.IsNullOrWhiteSpace(envConn))
            {
                string candidate = envConn.Trim();
                if (TryOpenConnection(candidate, timeoutSeconds: 5, out dataSource, out errorMessage))
                {
                    ConnectionString = candidate;
                    return true;
                }
                return false;
            }

            List<string> candidates = new List<string>();
            void AddCandidate(string connStr)
            {
                if (string.IsNullOrWhiteSpace(connStr)) return;
                string trimmed = connStr.Trim();
                foreach (string existing in candidates)
                {
                    if (string.Equals(existing, trimmed, StringComparison.OrdinalIgnoreCase))
                        return;
                }
                candidates.Add(trimmed);
            }

            AddCandidate(ConnectionString);
            AddCandidate(DefaultConnectionString);
            AddCandidate(@"Server=.\SQLEXPRESS;Database=CAFE;Integrated Security=True;TrustServerCertificate=True;");
            AddCandidate(@"Server=(localdb)\MSSQLLocalDB;Database=CAFE;Integrated Security=True;TrustServerCertificate=True;");

            List<string> errors = new List<string>();
            foreach (string candidate in candidates)
            {
                if (TryOpenConnection(candidate, timeoutSeconds: 3, out dataSource, out string err))
                {
                    ConnectionString = candidate;
                    return true;
                }
                errors.Add(err);
            }

            errorMessage = errors.Count > 0 ? errors[0] : "Không có chuỗi kết nối SQL Server hợp lệ.";
            return false;
        }

        private static bool TryOpenConnection(string connectionString, int timeoutSeconds, out string dataSource, out string error)
        {
            dataSource = "";
            error = "";
            try
            {
                SqlConnectionStringBuilder builder = new SqlConnectionStringBuilder(connectionString)
                {
                    ConnectTimeout = timeoutSeconds
                };
                dataSource = builder.DataSource;
                using (SqlConnection conn = new SqlConnection(builder.ConnectionString))
                {
                    conn.Open();
                }
                return true;
            }
            catch (Exception ex)
            {
                error = $"[{dataSource}] {ex.Message}";
                return false;
            }
        }

        public static SqlConnection GetConnection()
        {
            return new SqlConnection(ConnectionString);
        }

        public static DataTable ExecuteQuery(string query, SqlParameter[] parameters = null)
        {
            using (SqlConnection conn = GetConnection())
            {
                using (SqlCommand cmd = new SqlCommand(query, conn))
                {
                    if (parameters != null)
                    {
                        cmd.Parameters.AddRange(parameters);
                    }
                    using (SqlDataAdapter adapter = new SqlDataAdapter(cmd))
                    {
                        DataTable dt = new DataTable();
                        adapter.Fill(dt);
                        return dt;
                    }
                }
            }
        }

        public static int ExecuteNonQuery(string query, SqlParameter[] parameters = null)
        {
            using (SqlConnection conn = GetConnection())
            {
                conn.Open();
                using (SqlCommand cmd = new SqlCommand(query, conn))
                {
                    if (parameters != null)
                    {
                        cmd.Parameters.AddRange(parameters);
                    }
                    return cmd.ExecuteNonQuery();
                }
            }
        }

        public static object ExecuteScalar(string query, SqlParameter[] parameters = null)
        {
            using (SqlConnection conn = GetConnection())
            {
                conn.Open();
                using (SqlCommand cmd = new SqlCommand(query, conn))
                {
                    if (parameters != null)
                    {
                        cmd.Parameters.AddRange(parameters);
                    }
                    return cmd.ExecuteScalar();
                }
            }
        }
    }
}