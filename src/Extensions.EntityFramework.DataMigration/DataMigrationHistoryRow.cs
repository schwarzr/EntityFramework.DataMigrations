using System.ComponentModel.DataAnnotations;
using Extensions.DataMigration;

namespace Extensions.EntityFramework.DataMigration
{
    public class DataMigrationHistoryRow
    {
        [StringLength(MigrationDiscovery.MaxIdLength)]
        [Key]
        public string MigrationId { get; set; }
    }
}