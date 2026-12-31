namespace ChilliCream.Nitro.CommandLine;

internal static class Opt<TOption> where TOption : new()
{
    private static readonly Lock s_lock = new();
    private static TOption? s_instance;

    public static TOption Instance
    {
        get
        {
            if (s_instance == null)
            {
                lock (s_lock)
                {
                    s_instance ??= new();
                }
            }

            return s_instance;
        }
    }
}
