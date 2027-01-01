using System.Globalization;

namespace Foam.Analyzers.Helpers;

internal static class PrivateCompositionNames
{
    public const string TypeArgumentRejection = "private step type argument";

    public static string Type(string method) => "__FoamStep_" + method;

    public static string Factory(string method) => "__FoamCreate_" + method;

    public static string HelperPrefix(string method)
        => method == "Execute" ? "Execute_" : "__FoamPrivate_" + method.Replace("_", "__") + "_";

    public static string InputField(int index) => "__FoamInput" + index.ToString(CultureInfo.InvariantCulture);
}
