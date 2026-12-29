using System;
using System.Threading;
using System.Threading.Tasks;
using Extensions.Test.Model;
using Xunit;
#if NETFRAMEWORK
using System.Data.Entity;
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
    public class MigrationCancellationTest
    {
        [Theory]
        [InlineData(0, false)]
        [InlineData(1, false)]
        [InlineData(1, true)]
        [InlineData(2, false)]
        [InlineData(2, true)]
        public async Task CancellationStopsTheBatchAndRollsBackWrites(int cancelAfter, bool callerOwnsTransaction)
        {
            var connection = $"Data Source=(localdb)\\mssqllocaldb; Integrated Security=true; Initial Catalog={Guid.NewGuid():N}";
            using (var source = new CancellationTokenSource())
            using (var context = new CancellationContext(connection))
            using (var cleanup = new DropDatabase<CancellationContext>(context))
            {
#if NETFRAMEWORK
                context.Database.Create();
#else
                await context.Database.EnsureCreatedAsync();
#endif
                var migrator = new DataMigrator(context, new DataMigrationOptions());
                Assert.Equal(new[] { nameof(First), nameof(Second) }, await migrator.GetPendingMigrationsAsync());
                context.AfterSave = token =>
                {
                    Assert.Equal(source.Token, token);
                    if (context.Started == cancelAfter)
                    {
                        source.Cancel();
                    }
                };

                if (cancelAfter == 0)
                {
                    source.Cancel();
                }

                using (var transaction = callerOwnsTransaction ? context.Database.BeginTransaction() : null)
                {
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => migrator.MigrateAsync(source.Token));
                    Assert.Equal(cancelAfter, context.Started);
                    transaction?.Rollback();
                }

                using (var fresh = new CancellationContext(connection))
                {
                    Assert.False(await fresh.Currencies.AnyAsync());
                    Assert.Empty(await new DataMigrator(fresh, new DataMigrationOptions()).GetAppliedMigrationsAsync());
                }
            }
        }

        public class CancellationContext : BaseContext
        {
            public CancellationContext(string connection)
#if NETFRAMEWORK
                : base(connection)
#else
                : base(new DbContextOptionsBuilder<CancellationContext>().UseSqlServer(connection).UseDataMigrations().Options)
#endif
            {
            }

            public int Started { get; private set; }

            public Action<CancellationToken> AfterSave { get; set; }

            public void AddCurrency(string code)
            {
                Started++;
                Currencies.Add(new Currency { Id = Guid.NewGuid(), IsoCode = code });
            }

            public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
            {
                var count = await base.SaveChangesAsync(cancellationToken);
                AfterSave?.Invoke(cancellationToken);
                return count;
            }
        }

        public class First : IDataMigration<CancellationContext>
        {
            public Task ApplyAsync(CancellationContext context, CancellationToken cancellationToken)
            {
                context.AddCurrency("CHF");
                return Task.CompletedTask;
            }
        }

        public class Second : IDataMigration<CancellationContext>
        {
            public Task ApplyAsync(CancellationContext context, CancellationToken cancellationToken)
            {
                context.AddCurrency("USD");
                return Task.CompletedTask;
            }
        }
    }
}
