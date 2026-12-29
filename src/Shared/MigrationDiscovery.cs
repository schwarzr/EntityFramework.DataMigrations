using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Extensions.DataMigration
{
    internal static class MigrationDiscovery
    {
        internal const int MaxIdLength = 150;

        internal static IReadOnlyDictionary<string, Type> Discover(Assembly assembly, Type migrationInterface, Func<Type, string> getId)
        {
            var migrations = new Dictionary<string, Type>(StringComparer.Ordinal);
            foreach (var type in assembly.GetTypes())
            {
                if (!type.GetInterfaces().Any(migrationInterface.IsAssignableFrom))
                {
                    continue;
                }

                if (type.IsAbstract || type.ContainsGenericParameters)
                {
                    throw new InvalidOperationException($"Migration '{type.FullName}' in '{assembly.GetName().Name}' cannot be abstract or open generic.");
                }

                if (!type.IsValueType && type.GetConstructor(Type.EmptyTypes) == null)
                {
                    throw new InvalidOperationException($"Migration '{type.FullName}' in '{assembly.GetName().Name}' requires a public parameterless constructor.");
                }

                var id = getId(type);
                if (string.IsNullOrWhiteSpace(id) || id.Length > MaxIdLength)
                {
                    throw new InvalidOperationException($"Migration '{type.FullName}' in '{assembly.GetName().Name}' requires a non-blank ID of at most {MaxIdLength} characters.");
                }

                if (migrations.TryGetValue(id, out var existing))
                {
                    throw new InvalidOperationException($"Migrations '{existing.FullName}' and '{type.FullName}' in '{assembly.GetName().Name}' share ID '{id}'.");
                }

                migrations.Add(id, type);
            }

            return migrations;
        }
    }
}
