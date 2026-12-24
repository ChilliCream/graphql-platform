using HotChocolate.Fusion.ApolloFederation;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Logging.Contracts;
using HotChocolate.Types;
using static HotChocolate.Fusion.Properties.CompositionResources;
using ValidationLogSeverity = HotChocolate.Logging.LogSeverity;
using ValidationLogEntryCodes = HotChocolate.Logging.LogEntryCodes;

namespace HotChocolate.Fusion.Extensions;

internal static class CompositionLogExtensions
{
    extension(ICompositionLog log)
    {
        public void WriteValidationLog(
            IValidationLog validationLog,
            ISchemaDefinition schema,
            LogSeverity invalidFieldDeprecationSeverity)
        {
            foreach (var entry in validationLog)
            {
                // The deprecation-consistency finding (an implementing field deprecated while the
                // interface field is not) is surfaced at a configurable severity so composition can
                // treat it as a warning; every other finding keeps its validator severity.
                var severity =
                    entry.Code == ValidationLogEntryCodes.InvalidFieldDeprecation
                        ? invalidFieldDeprecationSeverity
                        : MapLogSeverity(entry.Severity);

                var builder =
                    LogEntryBuilder.New()
                        .SetMessage(
                            CompositionLogExtensions_EntryMessageWithSchemaName,
                            entry.Message,
                            schema.Name)
                        .SetCode(entry.Code)
                        .SetSeverity(severity)
                        .SetCoordinate(entry.Coordinate)
                        .SetTypeSystemMember(entry.TypeSystemMember)
                        .SetSchema(schema)
                        .SetExtensions(entry.Extensions);

                if (entry.Code == ValidationLogEntryCodes.UndefinedDirective
                    && entry.TypeSystemMember is IDirectivesProvider member)
                {
                    var resolution = GetUndefinedDirectiveResolution(member);

                    if (resolution is not null)
                    {
                        builder.SetResolution(resolution, schema.Name);
                    }
                }

                log.Write(builder.Build());
            }
        }

        // The validator entry names the member, not the directive, so a fix is only proposed when
        // the member has exactly one distinct undefined directive.
        private static string? GetUndefinedDirectiveResolution(IDirectivesProvider member)
        {
            string? undefinedDirectiveName = null;

            foreach (var directive in member.Directives)
            {
                if (directive.Definition is not IMissingDirectiveDefinition)
                {
                    continue;
                }

                if (undefinedDirectiveName is null)
                {
                    undefinedDirectiveName = directive.Name;
                }
                else if (!undefinedDirectiveName.Equals(directive.Name, StringComparison.Ordinal))
                {
                    return null;
                }
            }

            return undefinedDirectiveName switch
            {
                FederationDirectiveNames.Extends => CompositionLogExtensions_UndefinedExtends_Resolution,
                FederationDirectiveNames.Requires => CompositionLogExtensions_UndefinedRequires_Resolution,
                _ => null
            };
        }

        private static LogSeverity MapLogSeverity(ValidationLogSeverity severity)
        {
            return severity switch
            {
                ValidationLogSeverity.Info => LogSeverity.Info,
                ValidationLogSeverity.Warning => LogSeverity.Warning,
                ValidationLogSeverity.Error => LogSeverity.Error,
                _ => throw new ArgumentOutOfRangeException(nameof(severity), severity, null)
            };
        }
    }
}
