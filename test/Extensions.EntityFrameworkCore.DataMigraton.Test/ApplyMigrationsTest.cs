using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Extensions.EntityFrameworkCore.Database;
using Extensions.EntityFrameworkCore.DataMigration;
using Extensions.EntityFrameworkCore.Migrations;
using Extensions.Test.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Extensions.EntityFrameworkCore.DataMigraton.Test
{
    public class ApplyMigrationsTest
    {
        private readonly InMemoryDatabaseRoot _databaseRoot = new InMemoryDatabaseRoot();

        public ApplyMigrationsTest()
        {
            DatabaseId = Guid.NewGuid();
        }

        public Guid DatabaseId { get; }

        [Theory]
        [InlineData(new object[] { (object)DatabaseTarget.ImMemory })]
        [InlineData(new object[] { (object)DatabaseTarget.SqlServer })]
        public async Task ApplyMigratonsFromDefaultAndExternalAssembly_ExpectsOk(DatabaseTarget target)
        {
            using (var sp = CreateServiceProvider(target))
            {
                var ctx = sp.GetRequiredService<TestContext>();
                await ctx.Database.EnsureCreatedAsync();

                var migrator = ctx.DataMigrator();
                await migrator.MigrateAsync();

                using (var spExternal = CreateServiceProvider(target, true, false))
                {
                    var ctxExternal = spExternal.GetRequiredService<TestContext>();
                    var migratorExternal = ctxExternal.DataMigrator();
                    await migratorExternal.MigrateAsync();

                    var applied = await migrator.GetAppliedMigrationsAsync();
                    applied = applied.Concat(await migratorExternal.GetAppliedMigrationsAsync());

                    Assert.Equal(new[] { nameof(D0000001_InitialDataMigration), AddDummyCustomer.MigrationId, nameof(ExternalMigration) }, applied);
                }
            }
        }

        [Theory]
        [InlineData(new object[] { (object)DatabaseTarget.ImMemory })]
        [InlineData(new object[] { (object)DatabaseTarget.SqlServer })]
        public async Task ApplyMigratonsFromDefaultAssembly_ExpectsOk(DatabaseTarget target)
        {
            using (var sp = CreateServiceProvider(target))
            {
                var ctx = sp.GetRequiredService<TestContext>();

                await ctx.Database.EnsureCreatedAsync();

                var migrator = ctx.DataMigrator();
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
            using (var sp = CreateServiceProvider(DatabaseTarget.SqlServer))
            {
                var ctx = sp.GetRequiredService<TestContext>();
                await ctx.Database.EnsureCreatedAsync();
                var migrator = ctx.DataMigrator();
                var currency = new Currency { Id = Guid.NewGuid(), IsoCode = "CHF" };
                ctx.Currencies.Add(currency);
                await ctx.SaveChangesAsync();
                ctx.ChangeTracker.AutoDetectChangesEnabled = autoDetectChanges;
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
            using (var sp = CreateServiceProvider(DatabaseTarget.SqlServer))
            {
                var ctx = sp.GetRequiredService<TestContext>();
                await ctx.Database.EnsureCreatedAsync();
                var migrator = ctx.DataMigrator();
                var failure = new InvalidOperationException("Customer save failed.");
                ctx.SavingChanges += (sender, args) =>
                {
                    if (ctx.Customers.Local.Any())
                    {
                        throw failure;
                    }
                };

                using (var transaction = callerOwnsTransaction ? await ctx.Database.BeginTransactionAsync() : null)
                {
                    Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.MigrateAsync()));
                    transaction?.Rollback();
                }

                using (var scope = sp.CreateScope())
                {
                    var fresh = scope.ServiceProvider.GetRequiredService<TestContext>();
                    Assert.False(await fresh.Currencies.AnyAsync());
                    Assert.False(await fresh.Countries.AnyAsync());
                    Assert.False(await fresh.Customers.AnyAsync());
                    Assert.False(await fresh.Set<DataMigrationHistoryRow>().AnyAsync());
                }
            }
        }

        [Fact]
        public async Task MigrateAsync_WithAnAppendedMigration_AppliesItOnlyOnce()
        {
            using (var sp = CreateServiceProvider(DatabaseTarget.SqlServer))
            {
                var ctx = sp.GetRequiredService<TestContext>();
                await ctx.Database.EnsureCreatedAsync();
                var initialId = nameof(D0000001_InitialDataMigration);
                var options = new DbContextOptionsBuilder<BaseContext>()
                    .UseSqlServer(ctx.Database.GetConnectionString())
                    .UseDataMigrations()
                    .Options;

                using (var initial = new BaseContext(options))
                {
                    Assert.Equal(new[] { initialId }, await initial.DataMigrator().MigrateAsync());
                }

                Assert.Equal(new[] { AddDummyCustomer.MigrationId }, await ctx.DataMigrator().MigrateAsync());
                var customerId = await ctx.Customers.Select(c => c.Id).SingleAsync();

                using (var scope = sp.CreateScope())
                {
                    var fresh = scope.ServiceProvider.GetRequiredService<TestContext>();
                    var rerun = fresh.DataMigrator();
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
            using (var sp = CreateServiceProvider(DatabaseTarget.SqlServer))
            {
                var ctx = sp.GetRequiredService<TestContext>();
                await ctx.Database.EnsureCreatedAsync();
                var migrator = new DataMigrator(ctx, new DataMigrationOptions
                {
                    MigrationAssembly = typeof(ApplyMigrationsTest).Assembly.GetName().Name
                });

                Assert.Equal(new[] { "Z_Gap", "a_Original", "\u00c4_Next" }, await migrator.GetPendingMigrationsAsync());
                ctx.Set<DataMigrationHistoryRow>().AddRange(
                    new DataMigrationHistoryRow { MigrationId = "a_Original" },
                    new DataMigrationHistoryRow { MigrationId = "z_Gap" },
                    new DataMigrationHistoryRow { MigrationId = nameof(ExternalMigration) });
                await ctx.SaveChangesAsync();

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

        [Theory]
        [InlineData(new object[] { (object)DatabaseTarget.ImMemory })]
        [InlineData(new object[] { (object)DatabaseTarget.SqlServer })]
        public async Task ApplyMigratonsFromExternalAssembly_ExpectsOk(DatabaseTarget target)
        {
            using (var sp = CreateServiceProvider(target, true))
            {
                var ctx = sp.GetRequiredService<TestContext>();

                await ctx.Database.EnsureCreatedAsync();

                var migrator = ctx.DataMigrator();
                await migrator.MigrateAsync();

                var applied = await migrator.GetAppliedMigrationsAsync();
                var data = await ctx.Currencies.ToListAsync();

                Assert.Equal(new[] { nameof(ExternalMigration) }, applied);
                Assert.Single(data);
                Assert.Equal("CHF", data[0].IsoCode);
            }
        }

        [Theory]
        [InlineData(new object[] { (object)DatabaseTarget.ImMemory })]
        [InlineData(new object[] { (object)DatabaseTarget.SqlServer })]
        public async Task ApplyMigratonsWithSurroundingTransaction_ExpectsOk(DatabaseTarget target)
        {
            using (var sp = CreateServiceProvider(target))
            {
                var ctx = sp.GetRequiredService<TestContext>();
                await ctx.Database.EnsureCreatedAsync();

                var migrator = ctx.DataMigrator();

                using (var transaction = await ctx.Database.BeginTransactionAsync())
                {
                    await migrator.MigrateAsync();
                    transaction.Commit();
                }

                var applied = await migrator.GetAppliedMigrationsAsync();

                Assert.Equal(new[] { nameof(D0000001_InitialDataMigration), AddDummyCustomer.MigrationId }, applied);
            }
        }

        [Theory]
        [InlineData(new object[] { (object)DatabaseTarget.SqlServer })]
        public async Task ApplyMigratonsWithSurroundingTransactionRollback_ExpectsEmptyDb(DatabaseTarget target)
        {
            using (var sp = CreateServiceProvider(target))
            {
                var ctx = sp.GetRequiredService<TestContext>();
                await ctx.Database.EnsureCreatedAsync();

                var migrator = ctx.DataMigrator();

                using (var transaction = await ctx.Database.BeginTransactionAsync())
                {
                    await migrator.MigrateAsync();
                }

                var applied = await migrator.GetAppliedMigrationsAsync();

                Assert.Empty(applied);
            }
        }

        private ServiceProvider CreateServiceProvider(DatabaseTarget target, bool useExternalMigrations = false, bool addDatabaseDeleter = true)
        {
            var services = new ServiceCollection();

            if (target == DatabaseTarget.ImMemory)
            {
                services.AddDbContext<TestContext>(builder =>
                    builder.UseInMemoryDatabase(DatabaseId.ToString("N"), _databaseRoot)
                        .ConfigureWarnings(options => options.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                        .UseDataMigrations(p => p.MigrationAssembly = useExternalMigrations ? "Extensions.EntityFrameworkCore.Migrations" : null)
                    );
            }
            else
            {
                services.AddDbContext<TestContext>(builder =>
                builder.UseSqlServer($"Data Source=(localdb)\\mssqllocaldb; Integrated Security=true; Initial Catalog={DatabaseId:N}")
                    .UseDataMigrations(p => p.MigrationAssembly = useExternalMigrations ? "Extensions.EntityFrameworkCore.Migrations" : null)
                );
            }

            if (addDatabaseDeleter)
            {
                services.AddSingleton<DropDatabase<TestContext>>();
            }

            var result = services.BuildServiceProvider();

            if (addDatabaseDeleter)
            {
                result.GetRequiredService<DropDatabase<TestContext>>();
            }

            return result;
        }

        // To detect redundant calls
    }
}