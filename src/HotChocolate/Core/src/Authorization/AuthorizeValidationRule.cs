using HotChocolate.Language;
using HotChocolate.Validation;

namespace HotChocolate.Authorization;

internal sealed class AuthorizeValidationRule(AuthorizationCache cache) : IDocumentValidatorRule
{
    private readonly AuthorizeValidationVisitor _visitor = new();
    private readonly AuthorizationCache _cache = cache ?? throw new ArgumentNullException(nameof(cache));

    public ushort Priority => ushort.MaxValue;

    public bool IsCacheable => false;

    public void Validate(DocumentValidatorContext context, DocumentNode document)
    {
        if (context.Schema.IsAuthorizedAtRequestLevel())
        {
            if (!_cache.TryGetDirectives(context.DocumentId.Value, out var directives))
            {
                _visitor.Visit(document, context);

                if (context.FatalErrorDetected)
                {
                    return;
                }

                directives = _cache.GetOrCreate(
                    context.DocumentId.Value,
                    static (_, collected) => collected,
                    context.GetAuthorizeDirectives());
            }

            context.SetAuthorizeDirectives(directives.Value);
        }
    }
}
