using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Extensions.DataMigration;

namespace Extensions.EntityFramework.DataMigration
{
    public class DataMigrator
    {
        private static ConcurrentDictionary<Type, Func<DbContext, object, CancellationToken, Task>> _invokerCache = new ConcurrentDictionary<Type, Func<DbContext, object, CancellationToken, Task>>();

        private readonly DbContext _context;
        private readonly Func<DbContext, object, CancellationToken, Task> _invoker;
        private readonly IReadOnlyDictionary<string, Type> _localMigrations;
        private readonly DataMigrationOptions _options;
        private readonly List<string> _orderedMigrationIds;

        public DataMigrator(DbContext context, DataMigrationOptions options)
        {
            _context = context;
            _options = options;

            var contextType = _context.GetType();
            var migrationsType = typeof(IDataMigration<>).MakeGenericType(contextType);

            MigrationsAssembly = string.IsNullOrEmpty(options.MigrationAssembly) ? contextType.Assembly : Assembly.Load(options.MigrationAssembly);
            _localMigrations = MigrationDiscovery.Discover(MigrationsAssembly, migrationsType, GetMigrationId);
            _orderedMigrationIds = _localMigrations.Keys.OrderBy(id => id, StringComparer.Ordinal).ToList();

            _invoker = _invokerCache.GetOrAdd(contextType, CreateInoker);
        }

        public Assembly MigrationsAssembly { get; }

        public async Task<IEnumerable<string>> GetAppliedMigrationsAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            var recorded = await GetRecordedMigrationIdsAsync(cancellationToken);
            return _orderedMigrationIds.Where(id => recorded.Contains(id, StringComparer.Ordinal)).ToList();
        }

        public async Task<IEnumerable<string>> GetPendingMigrationsAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            var recorded = await GetRecordedMigrationIdsAsync(cancellationToken);
            var lastAppliedIndex = _orderedMigrationIds.FindLastIndex(id => recorded.Contains(id, StringComparer.Ordinal));
            return _orderedMigrationIds.Skip(lastAppliedIndex + 1);
        }

        public async Task<IEnumerable<string>> MigrateAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pending = await GetPendingMigrationsAsync(cancellationToken);

            if (pending.Any())
            {
                if (!_context.Configuration.AutoDetectChangesEnabled)
                {
                    _context.ChangeTracker.DetectChanges();
                }

                if (_context.ChangeTracker.HasChanges())
                {
                    throw new InvalidOperationException("The context has unsaved changes. Use a dedicated context to run data migrations.");
                }

                using (var transaction = _context.Database.BeginTransactionIfNotYetRunnig())
                {
                    using (var historyContext = new DataMigrationContext(_context.Database.Connection))
                    {
                        historyContext.Database.UseTransaction(_context.Database.CurrentTransaction.UnderlyingTransaction);
                        foreach (var item in pending)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var migration = Activator.CreateInstance(_localMigrations[item]);
                            _context.ChangeTracker.Entries().ToList().ForEach(p => p.State = EntityState.Detached);

                            await _invoker(_context, migration, cancellationToken);
                            await _context.SaveChangesAsync(cancellationToken);

                            historyContext.HistoryRows.Add(new DataMigrationHistoryRow { MigrationId = item });
                            await historyContext.SaveChangesAsync(cancellationToken);
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                        transaction.Commit();
                    }
                }
            }

            return pending;
        }

        private static Func<DbContext, object, CancellationToken, Task> CreateInoker(Type contextType)
        {
            var param = Expression.Parameter(typeof(DbContext), "ctx");
            var param2 = Expression.Parameter(typeof(object), "migration");
            var param3 = Expression.Parameter(typeof(CancellationToken), "cancellationToken");

            var castedMigration = Expression.Convert(param2, typeof(IDataMigration<>).MakeGenericType(contextType));
            var castedContext = Expression.Convert(param, contextType);

            var body = Expression.Call(castedMigration, castedMigration.Type.GetMethod(nameof(IDataMigration<DbContext>.ApplyAsync)), castedContext, param3);

            return Expression.Lambda<Func<DbContext, object, CancellationToken, Task>>(body, param, param2, param3).Compile();
        }

        private static string GetMigrationId(Type migration)
        {
            var attribute = migration.GetCustomAttribute<MigrationIdAttribute>();
            return attribute == null ? migration.Name : attribute.MigrationId;
        }

        private async Task<List<string>> GetRecordedMigrationIdsAsync(CancellationToken cancellationToken)
        {
            using (var historyContext = new DataMigrationContext(_context.Database.Connection))
            {
                if (_context.Database.CurrentTransaction != null)
                {
                    historyContext.Database.UseTransaction(_context.Database.CurrentTransaction.UnderlyingTransaction);
                }

                return await historyContext.HistoryRows.Select(row => row.MigrationId).ToListAsync(cancellationToken);
            }
        }
    }
}