using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
#if NETFRAMEWORK
using System.Data.Entity;
using Extensions.EntityFramework.DataMigration;
#else
using Extensions.EntityFrameworkCore.DataMigration;
using Microsoft.EntityFrameworkCore;
#endif

namespace Extensions.DataMigration.Tests
{
    public class MigrationDiscoveryTest
    {
        private const string FiftyCharacters = "12345678901234567890123456789012345678901234567890";
        private const string MaximumId = FiftyCharacters + FiftyCharacters + FiftyCharacters;

        [Fact]
        public void OptionsDoNotEqualNull()
        {
            Assert.False(new DataMigrationOptions().Equals(null));
        }

        [Theory]
        [InlineData(typeof(NullId), "ID")]
        [InlineData(typeof(BlankId), "ID")]
        [InlineData(typeof(LongId), "150")]
        [InlineData(typeof(AbstractMigration), "abstract")]
        [InlineData(typeof(NoDefaultConstructor), "parameterless constructor")]
        [InlineData(typeof(OpenMigration<>), "generic")]
        [InlineData(typeof(DuplicateId), nameof(OtherDuplicateId))]
        public void DiscoveryRejectsInvalidPlanBeforeExecution(Type migration, string reason)
        {
            var contextType = typeof(DiscoveryContext<>).MakeGenericType(migration == typeof(OpenMigration<>) ? typeof(int) : migration);
            using (var context = (DbContext)Activator.CreateInstance(contextType))
            {
                var error = Assert.Throws<InvalidOperationException>(() => new DataMigrator(context, new DataMigrationOptions()));
                Assert.Contains(migration.Name, error.Message);
                Assert.Contains(migration.Assembly.GetName().Name, error.Message);
                Assert.Contains(reason, error.Message);
            }
        }

        [Fact]
        public void DiscoveryAcceptsMaximumIdWithoutConstructingMigration()
        {
            using (var context = new DiscoveryContext<ValidMigration>())
            {
                var migrator = new DataMigrator(context, new DataMigrationOptions());
                Assert.Equal(typeof(ValidMigration).Assembly, migrator.MigrationsAssembly);
            }
        }

        // Each closed context selects only the candidates for one discovery case.
        public class DiscoveryContext<T> : DbContext
        {
        }

        public class Candidate<T> : IDataMigration<DiscoveryContext<T>>
        {
            public Task ApplyAsync(DiscoveryContext<T> context, CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [MigrationId(null)]
        public class NullId : Candidate<NullId> { }

        [MigrationId(" ")]
        public class BlankId : Candidate<BlankId> { }

        [MigrationId(MaximumId + "1")]
        public class LongId : Candidate<LongId> { }

        public abstract class AbstractMigration : Candidate<AbstractMigration> { }

        public class NoDefaultConstructor : Candidate<NoDefaultConstructor>
        {
            public NoDefaultConstructor(string value) { }
        }

        public class OpenMigration<T> : Candidate<int> { }

        [MigrationId("D0001")]
        public class DuplicateId : Candidate<DuplicateId> { }

        [MigrationId("D0001")]
        public class OtherDuplicateId : Candidate<DuplicateId> { }

        [MigrationId(MaximumId)]
        public class ValidMigration : Candidate<ValidMigration>
        {
            public ValidMigration() => throw new InvalidOperationException("Discovery must not create instances.");
        }
    }
}
