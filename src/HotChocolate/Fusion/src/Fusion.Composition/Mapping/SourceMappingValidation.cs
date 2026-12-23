using HotChocolate.Fusion.ApolloConnect;
using HotChocolate.Fusion.Definitions;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Fusion.RouterContext;
using HotChocolate.Language;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.WellKnownDirectiveNames;
using ArgumentNames = HotChocolate.Fusion.WellKnownArgumentNames;

namespace HotChocolate.Fusion.Mapping;

internal static class SourceMappingValidation
{
    public static void Validate(
        MutableSchemaDefinition schema,
        RouterContextDefinition routerContext,
        bool connector,
        ICompositionLog log)
    {
        var translatedDirectives = schema.Features.Get<TranslatedConnectDirectives>();

        if (connector)
        {
            foreach (var directive in schema.Directives[HttpSource])
            {
                ValidateConnector(directive, null);
            }
        }

        foreach (var type in schema.Types.OfType<MutableComplexTypeDefinition>())
        {
            foreach (var field in type.Fields)
            {
                if (connector)
                {
                    foreach (var directive in field.Directives)
                    {
                        if (directive.Name == Http
                            || directive.Definition is MapMutableDirectiveDefinition)
                        {
                            ValidateConnector(directive, field.Coordinate);
                        }
                    }
                }

                foreach (var argument in field.Arguments)
                {
                    foreach (var directive in argument.Directives)
                    {
                        if (directive.Name is not (Is or Require)
                            || !directive.Arguments.TryGetValue(ArgumentNames.Field, out var value)
                            || value is not StringValueNode text)
                        {
                            continue;
                        }

                        var entries = new List<LogEntry>();
                        var place = directive.Name == Is ? MappingPlace.Is : MappingPlace.Require;
                        var validator = new MappingPlaceValidator(
                            routerContext,
                            schema,
                            place,
                            $"@{directive.Name}",
                            new SchemaCoordinate(type.Name, field.Name, argument.Name),
                            entries.Add,
                            translated: false);

                        var valid = validator.Validate(text.Value, template: false);

                        // The source schema rules own ordinary mappings that do not use extended syntax.
                        if (connector || validator.UsesExtendedSyntax)
                        {
                            foreach (var entry in entries)
                            {
                                log.Write(entry);
                            }
                        }

                        if (valid && validator.UsesExtendedSyntax && !connector)
                        {
                            schema.Features.Set(RequiresNitroRouter.Instance);
                        }
                    }
                }
            }
        }

        void ValidateConnector(Directive directive, SchemaCoordinate? field)
        {
            foreach (var argument in directive.Arguments)
            {
                switch (argument.Name)
                {
                    case ArgumentNames.Route or ArgumentNames.BaseUrl:
                        Check(
                            argument.Value,
                            argument.Name,
                            argument.Name,
                            MappingPlace.Request,
                            template: true);
                        break;

                    case ArgumentNames.Body
                        or ArgumentNames.QueryParams
                        or ArgumentNames.PathSegments:
                        Check(
                            argument.Value,
                            argument.Name,
                            argument.Name,
                            MappingPlace.Request,
                            template: false);
                        break;

                    case ArgumentNames.Selection or ArgumentNames.IsSuccess:
                        Check(
                            argument.Value,
                            argument.Name,
                            argument.Name,
                            MappingPlace.Response,
                            template: false);
                        break;

                    case ArgumentNames.Headers:
                        var headers = argument.Value is ListValueNode list
                            ? list.Items
                            : [argument.Value];
                        foreach (var header in headers.OfType<ObjectValueNode>())
                        {
                            foreach (var property in header.Fields
                                .Where(f => f.Name.Value == ArgumentNames.Value))
                            {
                                Check(
                                    property.Value,
                                    "headers.value",
                                    argument.Name,
                                    MappingPlace.Request,
                                    template: true);
                            }
                        }

                        break;

                    case ArgumentNames.Errors when argument.Value is ObjectValueNode errors:
                        foreach (var property in errors.Fields)
                        {
                            if (property.Name.Value is ArgumentNames.Message
                                or ArgumentNames.Extensions)
                            {
                                Check(
                                    property.Value,
                                    $"errors.{property.Name.Value}",
                                    argument.Name,
                                    MappingPlace.Response,
                                    template: false);
                            }
                        }

                        break;
                }
            }

            void Check(
                IValueNode value,
                string site,
                string argumentName,
                MappingPlace place,
                bool template)
            {
                if (value is StringValueNode text)
                {
                    var validator = new MappingPlaceValidator(
                        routerContext,
                        schema,
                        place,
                        site,
                        field ?? new SchemaCoordinate(
                            directive.Name,
                            argumentName: argumentName,
                            ofDirective: true),
                        log.Write,
                        translated: translatedDirectives?.Contains(directive) == true);
                    validator.Validate(text.Value, template);
                }
            }
        }
    }
}
