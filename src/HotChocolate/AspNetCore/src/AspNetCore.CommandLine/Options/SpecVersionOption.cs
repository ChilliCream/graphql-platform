using System.CommandLine;
using HotChocolate.Serialization;
using static HotChocolate.AspNetCore.CommandLine.Properties.AspNetCoreCommandLineResources;

namespace HotChocolate.AspNetCore.CommandLine;

/// <summary>
/// An option for selecting the GraphQL specification edition of the exported schema.
/// </summary>
internal sealed class SpecVersionOption : Option<string>
{
    public SpecVersionOption() : base("--spec-version")
    {
        Description = string.Format(
            SpecVersionOption_Description,
            string.Join(", ", GraphQLSpecVersions.SupportedValues));

        Validators.Add(result =>
        {
            var value = result.GetValue(this);

            if (value is not null && !GraphQLSpecVersions.TryParse(value, out _))
            {
                var supportedValues = GraphQLSpecVersions.SupportedValues.Select(v => $"'{v}'");

                result.AddError(
                    string.Format(
                        SpecVersionOption_UnknownSpecVersion,
                        value,
                        string.Join(", ", supportedValues)));
            }
        });
    }
}
