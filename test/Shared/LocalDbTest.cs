using System;
using System.Data;
using System.Threading.Tasks;
using Xunit;
#if EF6
using System.Data.SqlClient;
#else
using Microsoft.Data.SqlClient;
#endif

namespace Extensions.DataMigration.Tests
{
    public abstract class LocalDbTest : IAsyncLifetime
    {
        private const string LocalDb = @"Data Source=(localdb)\mssqllocaldb;Integrated Security=true;Pooling=false;Initial Catalog=";
        private readonly Lazy<string> _databaseName = new Lazy<string>(() => $"DataMigrationsTest_{Guid.NewGuid():N}");

        protected string LocalDbConnectionString => LocalDb + _databaseName.Value;

        public Task InitializeAsync() => Task.CompletedTask;

        public async Task DisposeAsync()
        {
            if (!_databaseName.IsValueCreated)
            {
                return;
            }

            // xUnit disposes the test after its contexts, even when a test assertion fails.
            using (var master = new SqlConnection(LocalDb + "master"))
            using (var command = master.CreateCommand())
            {
                command.CommandText = @"
                    DECLARE @drop nvarchar(256) = N'DROP DATABASE IF EXISTS ' + QUOTENAME(@name);
                    EXEC sys.sp_executesql @drop;";
                command.Parameters.Add("@name", SqlDbType.NVarChar, 128).Value = _databaseName.Value;
                await master.OpenAsync();
                await command.ExecuteNonQueryAsync();
            }
        }
    }
}
