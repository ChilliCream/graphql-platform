using System.Text;

namespace HotChocolate.Fusion.Docs;

internal static class FusionDocs
{
    public static string Root { get; } = FindRoot();

    public static string Slugify(string heading)
    {
        var slug = new StringBuilder(heading.Length);
        var pendingSeparator = false;

        foreach (var c in heading.ToLowerInvariant())
        {
            if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                if (pendingSeparator && slug.Length > 0)
                {
                    slug.Append('-');
                }

                slug.Append(c);
                pendingSeparator = false;
            }
            else
            {
                pendingSeparator = true;
            }
        }

        return slug.ToString();
    }

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var root = System.IO.Path.Combine(directory.FullName, "website", "content", "docs", "fusion");

            if (File.Exists(System.IO.Path.Combine(root, "structure.yaml")))
            {
                return root;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            "The folder website/content/docs/fusion was not found above "
            + AppContext.BaseDirectory
            + ".");
    }
}
