using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
#if EF6
using Extensions.EntityFramework.Database;
using Extensions.EntityFramework.DataMigration;
using Extensions.EntityFramework.DataMigraton.Test;
#else
using Extensions.EntityFrameworkCore.Database;
using Extensions.EntityFrameworkCore.DataMigration;
using Extensions.EntityFrameworkCore.DataMigraton.Test;
using Microsoft.EntityFrameworkCore;
#endif

namespace Extensions.DataMigration.Tests
{
    public class MigrationPlanTest
    {
        private const string First = "Z_Gap";
        private const string Second = "a_Original";
        private const string Third = "\u00c4_Next";

        public static TheoryData<string[], string[], string[]> Plans => new TheoryData<string[], string[], string[]>
        {
            { Array.Empty<string>(), Array.Empty<string>(), new[] { First, Second, Third } },
            { new[] { "Other" }, Array.Empty<string>(), new[] { First, Second, Third } },
            { new[] { Second, "z_Gap", "Other" }, new[] { Second }, new[] { Third } },
            { new[] { Third, First, Second }, new[] { First, Second, Third }, Array.Empty<string>() }
        };

        [Theory]
        [MemberData(nameof(Plans))]
        public async Task HistorySelectsAppliedAndPendingIdsInOrdinalOrder(string[] recorded, string[] applied, string[] pending)
        {
            var connection = $"Data Source=(localdb)\\mssqllocaldb; Integrated Security=true; Initial Catalog={Guid.NewGuid():N}";
#if EF6
            using (var context = new TestContext(connection))
#else
            using (var context = new TestContext(new DbContextOptionsBuilder<TestContext>().UseSqlServer(connection).UseDataMigrations().Options))
#endif
            using (var cleanup = new DropDatabase<TestContext>(context))
            {
                var rows = recorded.Select(id => new DataMigrationHistoryRow { MigrationId = id });
#if EF6
                context.Database.Create();
                using (var history = new DataMigrationContext(context.Database.Connection))
                {
                    history.HistoryRows.AddRange(rows);
                    await history.SaveChangesAsync();
                }
#else
                await context.Database.EnsureCreatedAsync();
                context.Set<DataMigrationHistoryRow>().AddRange(rows);
                await context.SaveChangesAsync();
#endif
                var options = new DataMigrationOptions { MigrationAssembly = typeof(MigrationPlanTest).Assembly.GetName().Name };
                foreach (var culture in new[] { "en-US", "sv-SE" })
                {
                    CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                    var preview = new DataMigrator(context, options);
                    Assert.Equal(applied, await preview.GetAppliedMigrationsAsync());
                    Assert.Equal(pending, await preview.GetPendingMigrationsAsync());
                }

                var migrator = new DataMigrator(context, options);
                Assert.Equal(pending, await migrator.MigrateAsync());
                Assert.Equal(applied.Concat(pending), await migrator.GetAppliedMigrationsAsync());
                Assert.Empty(await migrator.GetPendingMigrationsAsync());
            }
        }

        [MigrationId(First)]
        public class EarlierMigration : IDataMigration<TestContext>
        {
            public Task ApplyAsync(TestContext context, CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [MigrationId(Second)]
        public class RenamedMigration : IDataMigration<TestContext>
        {
            public Task ApplyAsync(TestContext context, CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [MigrationId(Third)]
        public class NextMigration : IDataMigration<TestContext>
        {
            public Task ApplyAsync(TestContext context, CancellationToken cancellationToken) => Task.CompletedTask;
        }
    }
}
