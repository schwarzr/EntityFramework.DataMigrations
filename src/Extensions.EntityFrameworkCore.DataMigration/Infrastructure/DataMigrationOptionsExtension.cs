using System;
using System.Linq;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Extensions.EntityFrameworkCore.DataMigration.Infrastructure
{
    public class DataMigrationOptionsExtension : IDbContextOptionsExtension
    {
        private readonly string _migrationAssembly;

        public DataMigrationOptionsExtension(DataMigrationOptions migrationOptions)
        {
            ArgumentNullException.ThrowIfNull(migrationOptions);
            _migrationAssembly = migrationOptions.MigrationAssembly;
            Info = new DataMigrationOptionsExtensionInfo(this);
        }

        public DbContextOptionsExtensionInfo Info { get; }

        public void ApplyServices(IServiceCollection services)
        {
            var oldCustomizer = services.LastOrDefault(p => !p.IsKeyedService && p.ServiceType == typeof(IModelCustomizer));
            if (oldCustomizer?.ImplementationType == null)
            {
                throw new InvalidOperationException("Configure the provider before UseDataMigrations and register IModelCustomizer with an implementation type, not a factory or instance.");
            }

            services.AddSingleton(new DataMigrationOptions { MigrationAssembly = _migrationAssembly });
            services.Remove(oldCustomizer);
            services.Add(ServiceDescriptor.Describe(oldCustomizer.ImplementationType, oldCustomizer.ImplementationType, oldCustomizer.Lifetime));
            var newCustomizer = typeof(DataMigrationModelCustomizer<>).MakeGenericType(oldCustomizer.ImplementationType);
            services.Add(ServiceDescriptor.Describe(typeof(IModelCustomizer), newCustomizer, oldCustomizer.Lifetime));
        }

        public virtual void Validate(IDbContextOptions options)
        {
        }

        private class DataMigrationOptionsExtensionInfo : DbContextOptionsExtensionInfo
        {
            private readonly DataMigrationOptionsExtension _extension;

            public DataMigrationOptionsExtensionInfo(DataMigrationOptionsExtension extension)
                : base(extension)
            {
                _extension = extension;
            }

            public override bool IsDatabaseProvider => false;

            public override string LogFragment => "DataMigrations ";

            public override int GetServiceProviderHashCode()
            {
                return _extension._migrationAssembly?.GetHashCode(StringComparison.Ordinal) ?? 0;
            }

            public override void PopulateDebugInfo(System.Collections.Generic.IDictionary<string, string> debugInfo)
            {
                if (!string.IsNullOrWhiteSpace(_extension._migrationAssembly))
                {
                    debugInfo.Add("DataMigrations.MigrationAssembly", _extension._migrationAssembly);
                }
            }

            public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other)
            {
                return other is DataMigrationOptionsExtensionInfo info
                    && string.Equals(_extension._migrationAssembly, info._extension._migrationAssembly, StringComparison.Ordinal);
            }
        }
    }
}