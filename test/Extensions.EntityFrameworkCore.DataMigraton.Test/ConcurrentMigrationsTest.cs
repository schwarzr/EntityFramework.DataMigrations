using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Extensions.EntityFrameworkCore.Database;
using Extensions.EntityFrameworkCore.DataMigration;
using Extensions.Test.Model;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Extensions.EntityFrameworkCore.DataMigraton.Test
{
    public class ConcurrentMigrationsTest
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task DuplicateHistoryInsert_RollsBackLosingWrite(bool callerOwnsTransaction)
        {
            var options = new DbContextOptionsBuilder<ConcurrentContext>()
                .UseSqlServer($"Data Source=(localdb)\\mssqllocaldb; Integrated Security=true; Initial Catalog={Guid.NewGuid():N}")
                .UseDataMigrations()
                .Options;

            using (var winner = new ConcurrentContext(options))
            using (var cleanup = new DropDatabase<ConcurrentContext>(winner))
            using (var loser = new ConcurrentContext(options))
            {
                await winner.Database.EnsureCreatedAsync();

                // Both runners select the migration before either records its ID.
                loser.RunCompetitorAsync = () => winner.DataMigrator().MigrateAsync();
                using (var transaction = callerOwnsTransaction ? await loser.Database.BeginTransactionAsync() : null)
                {
                    var error = await Assert.ThrowsAsync<DbUpdateException>(() => loser.DataMigrator().MigrateAsync());
                    Assert.Equal(2627, Assert.IsType<SqlException>(error.GetBaseException()).Number);
                    transaction?.Rollback();
                }

                using (var fresh = new ConcurrentContext(options))
                {
                    Assert.Equal(winner.CurrencyId, await fresh.Currencies.Select(c => c.Id).SingleAsync());
                    Assert.Equal(nameof(InsertCurrency), await fresh.Set<DataMigrationHistoryRow>().Select(h => h.MigrationId).SingleAsync());
                }
            }
        }

        public class ConcurrentContext : BaseContext
        {
            public ConcurrentContext(DbContextOptions<ConcurrentContext> options)
                : base(options)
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
