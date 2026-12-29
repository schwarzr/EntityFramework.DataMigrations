using System;

namespace Extensions.EntityFrameworkCore.DataMigration
{
    public class DataMigrationOptions : IEquatable<DataMigrationOptions>
    {
        public string MigrationAssembly { get; set; }

        public override bool Equals(object obj)
        {
            if (obj is DataMigrationOptions other)
            {
                return Equals(other);
            }

            return base.Equals(obj);
        }

        public bool Equals(DataMigrationOptions other)
        {
            return other != null && string.Equals(MigrationAssembly, other.MigrationAssembly, StringComparison.Ordinal);
        }

        public override int GetHashCode()
        {
            return MigrationAssembly?.GetHashCode() ?? 0;
        }
    }
}