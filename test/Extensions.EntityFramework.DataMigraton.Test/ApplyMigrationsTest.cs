using System;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Extensions.EntityFramework.Database;
using Extensions.EntityFramework.Database.DataMigrations;
using Extensions.EntityFramework.DataMigration;
using Extensions.EntityFrameworkCore.Migrations;
using Extensions.Test.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Extensions.EntityFramework.DataMigraton.Test
{
    public class ApplyMigrationsTest
    {
        public ApplyMigrationsTest()
        {
        }

        [Fact]
        public async Task ApplyMigratonsFromDefaultAndExternalAssembly_ExpectsOk()
        {
            using (var sp = CreateServiceProvider())
            {
                var ctx = sp.GetRequiredService<TestContext>();
                ctx.Database.CreateIfNotExists();

                var migrator = new DataMigrator(ctx, new DataMigrationOptions());
                await migrator.MigrateAsync();

                var migratorExternal = new DataMigrator(ctx, new DataMigrationOptions { MigrationAssembly = "Extensions.EntityFramework.Migration" });
                await migratorExternal.MigrateAsync();

                var applied = await migrator.GetAppliedMigrationsAsync();
                applied = applied.Concat(await migratorExternal.GetAppliedMigrationsAsync());

                Assert.Equal(new[] { nameof(D0000001_InitialDataMigration), AddDummyCustomer.MigrationId, nameof(ExternalMigration) }, applied);
            }
        }

        [Fact]
        public async Task ApplyMigratonsFromDefaultAssembly_ExpectsOk()
        {
            using (var sp = CreateServiceProvider())
            {
                var ctx = sp.GetRequiredService<TestContext>();
                ctx.Database.CreateIfNotExists();

                var migrator = new DataMigrator(ctx, new DataMigrationOptions());
                await migrator.MigrateAsync();

                var applied = await migrator.GetAppliedMigrationsAsync();

                Assert.Equal(new[] { nameof(D0000001_InitialDataMigration), AddDummyCustomer.MigrationId }, applied);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task PendingMigrations_RejectUnsavedChangesWithoutDetaching(bool autoDetectChanges)
        {
            using (var sp = CreateServiceProvider())
            {
                var ctx = sp.GetRequiredService<TestContext>();
                ctx.Database.CreateIfNotExists();
                var migrator = new DataMigrator(ctx, new DataMigrationOptions());
                var currency = new Currency { Id = Guid.NewGuid(), IsoCode = "CHF" };
                ctx.Currencies.Add(currency);
                await ctx.SaveChangesAsync();
                ctx.Configuration.AutoDetectChangesEnabled = autoDetectChanges;
                currency.Title = "Unsaved";

                await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.MigrateAsync());

                Assert.Equal(EntityState.Modified, ctx.Entry(currency).State);
                Assert.Empty(await migrator.GetAppliedMigrationsAsync());
                Assert.Null(await ctx.Currencies.Select(c => c.Title).SingleAsync());
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task SecondMigrationFails_RollsBackDataAndHistory(bool callerOwnsTransaction)
        {
            using (var sp = CreateServiceProvider())
            {
                var ctx = sp.GetRequiredService<TestContext>();
                ctx.Database.CreateIfNotExists();
                var migrator = new DataMigrator(ctx, new DataMigrationOptions());
                Assert.Empty(await migrator.GetAppliedMigrationsAsync());
                var failure = new InvalidOperationException("Customer save failed.");
                ((IObjectContextAdapter)ctx).ObjectContext.SavingChanges += (sender, args) =>
                {
                    if (ctx.Customers.Local.Any())
                    {
                        throw failure;
                    }
                };

                using (var transaction = callerOwnsTransaction ? ctx.Database.BeginTransaction() : null)
                {
                    Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.MigrateAsync()));
                    transaction?.Rollback();
                }

                using (var fresh = new TestContext(ctx.Database.Connection.ConnectionString))
                using (var history = new DataMigrationContext(fresh.Database.Connection))
                {
                    Assert.False(await fresh.Currencies.AnyAsync());
                    Assert.False(await fresh.Countries.AnyAsync());
                    Assert.False(await fresh.Customers.AnyAsync());
                    Assert.False(await history.HistoryRows.AnyAsync());
                }
            }
        }

        [Fact]
        public async Task MigrateAsync_WithAnAppendedMigration_AppliesItOnlyOnce()
        {
            using (var sp = CreateServiceProvider())
            {
                var ctx = sp.GetRequiredService<TestContext>();
                ctx.Database.CreateIfNotExists();
                var connectionString = ctx.Database.Connection.ConnectionString;
                var initialId = nameof(D0000001_InitialDataMigration);

                using (var initial = new BaseContext(connectionString))
                {
                    var first = new DataMigrator(initial, new DataMigrationOptions());
                    Assert.Equal(new[] { initialId }, await first.MigrateAsync());
                }

                var upgrade = new DataMigrator(ctx, new DataMigrationOptions());
                Assert.Equal(new[] { AddDummyCustomer.MigrationId }, await upgrade.MigrateAsync());
                var customerId = await ctx.Customers.Select(c => c.Id).SingleAsync();

                using (var fresh = new TestContext(connectionString))
                {
                    var rerun = new DataMigrator(fresh, new DataMigrationOptions());
                    Assert.Empty(await rerun.GetPendingMigrationsAsync());
                    var customer = await fresh.Customers.SingleAsync();
                    customer.FirstName = "Unsaved";
                    Assert.Empty(await rerun.MigrateAsync());
                    Assert.Equal(EntityState.Modified, fresh.Entry(customer).State);
                    Assert.Equal(new[] { initialId, AddDummyCustomer.MigrationId }, await rerun.GetAppliedMigrationsAsync());
                    Assert.Equal(customerId, await fresh.Customers.Select(c => c.Id).SingleAsync());
                }
            }
        }

        [Theory]
        [InlineData("en-US")]
        [InlineData("sv-SE")]
        public async Task MigrationIds_UseOrdinalOrderAndSkipEarlierGaps(string culture)
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            using (var sp = CreateServiceProvider())
            {
                var ctx = sp.GetRequiredService<TestContext>();
                ctx.Database.CreateIfNotExists();
                var migrator = new DataMigrator(ctx, new DataMigrationOptions
                {
                    MigrationAssembly = typeof(ApplyMigrationsTest).Assembly.GetName().Name
                });

                Assert.Equal(new[] { "Z_Gap", "a_Original", "\u00c4_Next" }, await migrator.GetPendingMigrationsAsync());
                using (var history = new DataMigrationContext(ctx.Database.Connection))
                {
                    history.HistoryRows.Add(new DataMigrationHistoryRow { MigrationId = "a_Original" });
                    history.HistoryRows.Add(new DataMigrationHistoryRow { MigrationId = "z_Gap" });
                    history.HistoryRows.Add(new DataMigrationHistoryRow { MigrationId = nameof(ExternalMigration) });
                    await history.SaveChangesAsync();
                }

                Assert.Equal(new[] { "a_Original" }, await migrator.GetAppliedMigrationsAsync());
                Assert.Equal(new[] { "\u00c4_Next" }, await migrator.MigrateAsync());
                Assert.Equal(new[] { "a_Original", "\u00c4_Next" }, await migrator.GetAppliedMigrationsAsync());
                Assert.Empty(await migrator.GetPendingMigrationsAsync());
            }
        }

        [MigrationId("Z_Gap")]
        public class EarlierMigration : IDataMigration<TestContext>
        {
            public Task ApplyAsync(TestContext context, CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [MigrationId("a_Original")]
        public class RenamedMigration : IDataMigration<TestContext>
        {
            public Task ApplyAsync(TestContext context, CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [MigrationId("\u00c4_Next")]
        public class NextMigration : IDataMigration<TestContext>
        {
            public Task ApplyAsync(TestContext context, CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [Fact]
        public async Task ApplyMigratonsFromExternalAssembly_ExpectsOk()
        {
            using (var sp = CreateServiceProvider())
            {
                var ctx = sp.GetRequiredService<TestContext>();

                ctx.Database.CreateIfNotExists();

                var migrator = new DataMigrator(ctx, new DataMigrationOptions { MigrationAssembly = "Extensions.EntityFramework.Migration" });
                await migrator.MigrateAsync();

                var applied = await migrator.GetAppliedMigrationsAsync();
                var data = await ctx.Currencies.ToListAsync();

                Assert.Equal(new[] { nameof(ExternalMigration) }, applied);
                Assert.Single(data);
                Assert.Equal("CHF", data[0].IsoCode);
            }
        }

        [Fact]
        public async Task ApplyMigratonsWithSurroundingTransaction_ExpectsOk()
        {
            using (var sp = CreateServiceProvider())
            {
                var ctx = sp.GetRequiredService<TestContext>();
                ctx.Database.Create();

                var migrator = new DataMigrator(ctx, new DataMigrationOptions());

                using (var transaction = ctx.Database.BeginTransaction())
                {
                    await migrator.MigrateAsync();
                    transaction.Commit();
                }

                var applied = await migrator.GetAppliedMigrationsAsync();

                Assert.Equal(new[] { nameof(D0000001_InitialDataMigration), AddDummyCustomer.MigrationId }, applied);
            }
        }

        [Fact]
        public async Task ApplyMigratonsWithSurroundingTransactionRollback_ExpectsEmptyDb()
        {
            using (var sp = CreateServiceProvider())
            {
                var ctx = sp.GetRequiredService<TestContext>();
                ctx.Database.Create();

                var migrator = new DataMigrator(ctx, new DataMigrationOptions());

                using (var transaction = ctx.Database.BeginTransaction())
                {
                    await migrator.MigrateAsync();
                }

                var applied = await migrator.GetAppliedMigrationsAsync();

                Assert.Empty(applied);
            }
        }

        private static ServiceProvider CreateServiceProvider()
        {
            var services = new ServiceCollection();

            services.AddSingleton<TestContext>(sp => new TestContext($"Data Source=(localdb)\\mssqllocaldb; Integrated Security=true; Initial Catalog={Guid.NewGuid():N}"));
            services.AddSingleton<DropDatabase<TestContext>>();

            var result = services.BuildServiceProvider();

            result.GetRequiredService<DropDatabase<TestContext>>();

            return result;
        }

        // To detect redundant calls
    }
}