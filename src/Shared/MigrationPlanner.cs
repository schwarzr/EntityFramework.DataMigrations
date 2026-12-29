using System;
using System.Collections.Generic;
using System.Linq;

namespace Extensions.DataMigration
{
    internal sealed class MigrationPlanner
    {
        private readonly List<string> _orderedIds;

        internal MigrationPlanner(IEnumerable<string> localIds)
        {
            _orderedIds = localIds.OrderBy(id => id, StringComparer.Ordinal).ToList();
        }

        internal IEnumerable<string> GetApplied(IEnumerable<string> recorded)
        {
            return _orderedIds.Where(id => recorded.Contains(id, StringComparer.Ordinal)).ToList();
        }

        internal IEnumerable<string> GetPending(IEnumerable<string> recorded)
        {
            // Resume after the last local match, without filling earlier gaps.
            var lastAppliedIndex = _orderedIds.FindLastIndex(id => recorded.Contains(id, StringComparer.Ordinal));
            return _orderedIds.Skip(lastAppliedIndex + 1);
        }
    }
}
