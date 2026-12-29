using System;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Data.SqlClient;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Extensions.EntityFramework.Database;
using Extensions.EntityFramework.DataMigration;
using Extensions.Test.Model;
using Xunit;

namespace Extensions.EntityFramework.DataMigraton.Test
{
    public class ConcurrentMigrationsTest
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task DuplicateHistoryInsert_RollsBackLosingWrite(bool callerOwnsTransaction)
        {
            var connectionString = $"Data Source=(localdb)\\mssqllocaldb; Integrated Security=true; Initial Catalog={Guid.NewGuid():N}";
            using (var winner = new ConcurrentContext(connectionString))
            using (var cleanup = new DropDatabase<ConcurrentContext>(winner))
            using (var loser = new ConcurrentContext(connectionString))
            {
                winner.Database.Create();
                var first = new DataMigrator(winner, new DataMigrationOptions());
                var second = new DataMigrator(loser, new DataMigrationOptions());
                Assert.Empty(await first.GetAppliedMigrationsAsync());

                // Both runners select the migration before either records its ID.
                loser.RunCompetitorAsync = () => first.MigrateAsync();
                using (var transaction = callerOwnsTransaction ? loser.Database.BeginTransaction() : null)
                {
                    var error = await Assert.ThrowsAsync<DbUpdateException>(() => second.MigrateAsync());
                    Assert.Equal(2627, Assert.IsType<SqlException>(error.GetBaseException()).Number);
                    transaction?.Rollback();
                }

                using (var fresh = new ConcurrentContext(connectionString))
                using (var history = new DataMigrationContext(fresh.Database.Connection))
                {
                    Assert.Equal(winner.CurrencyId, await fresh.Currencies.Select(c => c.Id).SingleAsync());
                    Assert.Equal(nameof(InsertCurrency), await history.HistoryRows.Select(h => h.MigrationId).SingleAsync());
                }
            }
        }

        public class ConcurrentContext : BaseContext
        {
            public ConcurrentContext(string connectionString)
                : base(connectionString)
            {
            }

            public Guid CurrencyId { get; } = Guid.NewGuid();

            public Func<Task> RunCompetitorAsync { get; set; }
        }

        public class InsertCurrency : IDataMigration<ConcurrentContext>
        {
            public async Task ApplyAsync(ConcurrentContext context, CancellationToken cancellationToken)
            {
                if (context.RunCompetitorAsync != null)
                {
                    await context.RunCompetitorAsync();
                }

                context.Currencies.Add(new Currency { Id = context.CurrencyId, IsoCode = "CHF" });
                await context.SaveChangesAsync(cancellationToken);
            }
        }
    }
}
