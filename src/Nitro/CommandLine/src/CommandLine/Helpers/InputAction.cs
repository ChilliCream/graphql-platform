namespace ChilliCream.Nitro.CommandLine.Helpers;

internal record InputAction
{
    public sealed record Select(int Index) : InputAction;

    public sealed record Next(int Index) : InputAction;

    public sealed record Break : InputAction;

    public sealed record None : InputAction;
}
