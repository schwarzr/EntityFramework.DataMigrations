using System;
using Extensions.EntityFrameworkCore.Database;
using Extensions.EntityFrameworkCore.DataMigration;
using Extensions.EntityFrameworkCore.DataMigration.Infrastructure;
using Extensions.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Extensions.EntityFrameworkCore.DataMigraton.Test
{
    public class DataMigratorModelCustomizerTest : IDisposable
    {
        private readonly IServiceProvider _serviceProvider;

        private bool disposedValue = false;

        public DataMigratorModelCustomizerTest()
        {
            _serviceProvider = CreateServiceProvider();
        }

        public void Dispose()
        {
            Dispose(true);
        }

        [Fact]
        public void ModelCustomizerAddsDataMigrationHistoryRow_ExpectsOk()
        {
            var ctx = _serviceProvider.GetRequiredService<TestContext>();

            var entity = ctx.Model.FindEntityType(typeof(DataMigrationHistoryRow));

            Assert.NotNull(entity);
            Assert.Equal("__DataMigrationHistory", entity.GetTableName());
        }

        [Fact]
        public void ProviderIdentityUsesTheConfiguredAssemblySnapshot()
        {
            var options = new DataMigrationOptions { MigrationAssembly = "First" };
            var extension = new DataMigrationOptionsExtension(options);
            var same = new DataMigrationOptionsExtension(new DataMigrationOptions { MigrationAssembly = "First" });
            options.MigrationAssembly = "Second";
            var different = new DataMigrationOptionsExtension(options);

            Assert.True(extension.Info.ShouldUseSameServiceProvider(same.Info));
            Assert.Equal(same.Info.GetServiceProviderHashCode(), extension.Info.GetServiceProviderHashCode());
            Assert.False(extension.Info.ShouldUseSameServiceProvider(different.Info));
            Assert.Contains("DataMigrations", extension.Info.LogFragment);
        }

        [Fact]
        public void DefaultAndExternalContextsResolveTheirOwnMigrationAssemblies()
        {
            var externalAssembly = typeof(ExternalMigration).Assembly;
            DataMigrationOptions captured = null;
            var options = new DbContextOptionsBuilder<TestContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .UseDataMigrations(o =>
                {
                    o.MigrationAssembly = externalAssembly.GetName().Name;
                    captured = o;
                })
                .Options;
            captured.MigrationAssembly = null;

            using (var external = new TestContext(options))
            {
                var local = _serviceProvider.GetRequiredService<TestContext>();
                Assert.Same(typeof(TestContext).Assembly, local.DataMigrator().MigrationsAssembly);
                Assert.Same(externalAssembly, external.DataMigrator().MigrationsAssembly);
            }
        }

        [Fact]
        public void HistoryMappingPreservesTheActiveModelCustomizer()
        {
            var services = new ServiceCollection();
            services.AddSingleton<IModelCustomizer, ModelCustomizer>();
            services.AddSingleton<IModelCustomizer, Customizer>();
            new DataMigrationOptionsExtension(new DataMigrationOptions()).ApplyServices(services);

            using (var provider = services.BuildServiceProvider())
            {
                var model = new ModelBuilder();
                provider.GetRequiredService<IModelCustomizer>().Customize(model, _serviceProvider.GetRequiredService<TestContext>());
                Assert.NotNull(model.Model.FindAnnotation("Test:Customized"));
                Assert.Equal("__DataMigrationHistory", model.Model.FindEntityType(typeof(DataMigrationHistoryRow)).GetTableName());
            }
        }

        [Theory]
        [InlineData("missing")]
        [InlineData("instance")]
        [InlineData("factory")]
        public void UnsupportedModelCustomizerReportsTheRequiredRegistration(string registration)
        {
            var services = new ServiceCollection();
            if (registration == "instance")
            {
                services.AddSingleton<IModelCustomizer>(new Customizer());
            }
            else if (registration == "factory")
            {
                services.AddSingleton<IModelCustomizer>(_ => new Customizer());
            }

            var extension = new DataMigrationOptionsExtension(new DataMigrationOptions());
            var error = Assert.Throws<InvalidOperationException>(() => extension.ApplyServices(services));
            Assert.Contains(nameof(IModelCustomizer), error.Message);
            Assert.Contains("implementation type", error.Message);
        }

        private sealed class Customizer : IModelCustomizer
        {
            public void Customize(ModelBuilder modelBuilder, DbContext context)
            {
                modelBuilder.HasAnnotation("Test:Customized", true);
            }
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!disposedValue)
            {
                if (disposing)
                {
                    if (_serviceProvider is IDisposable disp)
                    {
                        disp.Dispose();
                    }
                }

                disposedValue = true;
            }
        }

        private static IServiceProvider CreateServiceProvider()
        {
            var services = new ServiceCollection();
            services.AddDbContext<TestContext>(builder =>
                builder.UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                    .UseDataMigrations()
                );

            return services.BuildServiceProvider();
        }

        // To detect redundant calls
    }
}