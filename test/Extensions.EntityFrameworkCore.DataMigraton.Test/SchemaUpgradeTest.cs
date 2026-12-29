using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Extensions.EntityFrameworkCore.DataMigration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Extensions.EntityFrameworkCore.DataMigraton.Test
{
    public class SchemaUpgradeTest
    {
        private const string InitialSchema = "20250101000000_CreateOrders";

        [Fact]
        public async Task AddingHistoryToPopulatedDatabase_BackfillsOnlyMissingCurrenciesOnce()
        {
            var options = new DbContextOptionsBuilder<ShopContext>()
                .UseSqlServer($"Data Source=(localdb)\\mssqllocaldb; Integrated Security=true; Initial Catalog={Guid.NewGuid():N}")
                .UseDataMigrations()
                .Options;

            using (var original = new ShopContext(options))
            using (var cleanup = new DropDatabase<ShopContext>(original))
            {
                await original.Database.MigrateAsync(InitialSchema);
                original.Orders.AddRange(new Order { Id = "A" }, new Order { Id = "B", Currency = "EUR" });
                await original.SaveChangesAsync();

                using (var upgrade = new ShopContext(options))
                {
                    await upgrade.Database.MigrateAsync();
                    Assert.Equal(new[] { nameof(BackfillCurrency) }, await upgrade.DataMigrator().MigrateAsync());
                }

                using (var fresh = new ShopContext(options))
                {
                    Assert.Equal(nameof(BackfillCurrency), await fresh.Set<DataMigrationHistoryRow>().Select(h => h.MigrationId).SingleAsync());
                    var orders = fresh.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, o.Currency });
                    var upgraded = await orders.ToListAsync();
                    Assert.Equal(new[] { new { Id = "A", Currency = "USD" }, new { Id = "B", Currency = "EUR" } }, upgraded);

                    Assert.Empty(await fresh.DataMigrator().MigrateAsync());
                    Assert.Equal(upgraded, await orders.ToListAsync());
                }
            }
        }

        public class ShopContext : DbContext
        {
            public ShopContext(DbContextOptions<ShopContext> options)
                : base(options)
            {
            }

            public DbSet<Order> Orders { get; set; }
        }

        public class Order
        {
            public string Id { get; set; }

            public string Currency { get; set; }
        }

        [DbContext(typeof(ShopContext))]
        [Migration(InitialSchema)]
        public class CreateOrders : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder)
            {
                migrationBuilder.CreateTable(
                    name: "Orders",
                    columns: table => new
                    {
                        Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                        Currency = table.Column<string>(type: "nvarchar(max)", nullable: true)
                    },
                    constraints: table => table.PrimaryKey("PK_Orders", o => o.Id));
            }
        }

        [DbContext(typeof(ShopContext))]
        [Migration("20250102000000_AddDataMigrationHistory")]
        public class AddDataMigrationHistory : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder)
            {
                migrationBuilder.CreateTable(
                    name: "__DataMigrationHistory",
                    columns: table => new { MigrationId = table.Column<string>(type: "nvarchar(150)", nullable: false) },
                    constraints: table => table.PrimaryKey("PK_DataMigrationHistory", h => h.MigrationId));
            }
        }

        public class BackfillCurrency : IDataMigration<ShopContext>
        {
            public Task ApplyAsync(ShopContext context, CancellationToken cancellationToken)
            {
                return context.Orders.Where(o => o.Currency == null)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(o => o.Currency, "USD"), cancellationToken);
            }
        }
    }
}
