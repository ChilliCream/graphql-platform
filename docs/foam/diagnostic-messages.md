# Write a Foam diagnostic

This page says how a Foam build message is put together and what its page in `website/content/docs/foam/diagnostics` contains. The [diagnostics overview](https://chillicream.com/docs/foam/diagnostics) lists all codes.

## Message anatomy

Each diagnostic has a noun phrase as its title and one cause with one way to fix it. `FoamMessage` formats the parts below. The generator and the analyzer pass the parts to `FoamDiagnosticBuilder`; they do not format whole messages where they report.

1. **What:** Name the exact step, input and value. Put names and source expressions in single quotes.
2. **Found:** State what Foam observed. Name the actual types, errors, unchecked path or candidates, not only the rule that failed.
3. **Fix:** Show the edit with names from the program. Pass an abstract edit to `FoamDiagnosticBuilder.Fix(FixSuggestion)`. The builder renders it in the style of the innermost composition, as methods or as query clauses.
4. **Avoid:** Add this only when a tempting workaround leaves the problem in place.
5. **Docs:** `DiagnosticDocs` appends the web address of the page and its path in the Foam package.

The parts are joined with a single space and stay on one line for `dotnet build`, also when they contain source text. A message of 300 to 400 characters is fine. When the fix needs a declaration or a name that Foam cannot infer, say what the author has to supply. Do not invent a candidate.

## Properties

Every compile-time diagnostic has these keys. A value is an empty string when it does not apply, except for `foam.docs`. Tools read these values, not the text of the message.

| Key               | Value                                                                                                                                                                                                                                                                    |
| ----------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `foam.step`       | The fully qualified name of the affected step. For a missing or ambiguous target, the enclosing step if it is known.                                                                                                                                                     |
| `foam.input`      | The declared name of the affected input.                                                                                                                                                                                                                                 |
| `foam.fact`       | The condition that is required or not proven.                                                                                                                                                                                                                            |
| `foam.candidates` | The distinct fully qualified symbols, separated by `;`, ordered by the distance of their namespace to the reporting step and then by name. The property holds the full list. The message shows at most five candidates, followed by "and N more" when some are left out. |
| `foam.fix`        | The suggested C# code, without explanation, outer quotes or the docs part.                                                                                                                                                                                               |
| `foam.docs`       | The path of the page in the Foam package, such as `docs/diagnostics/foam401.md`.                                                                                                                                                                                         |

Report the first error of a root cause and stop checking what depends on it, also across the generator and the analyzer. Do not suppress independent diagnostics in unrelated declarations or branches. Use the failing source span as the primary location, and attach related locations when they are known, such as the candidates or the unchecked path. Foam does not suppress diagnostics of the C# compiler, except for the exhaustiveness warnings that it reports itself.

Runtime exceptions carry `foam.code` and `foam.docs` in `Exception.Data` and link to the online page through `HelpLink`. If the place that throws knows a step type or a source location, the message and `Exception.Data` also carry `foam.step` or `foam.location`.

## The page of a code

Add `website/content/docs/foam/diagnostics/foamNNN.md` and a row in `index.md` next to it. `GuideTests` and `RuntimeDiagnosticCatalogTests` compare the overview with the codes in the source. A page has these sections:

- **What you saw:** the exact message with realistic names.
- **Why it fires:** the rule, and what Foam could not guarantee without it.
- **How to fix it:** one subsection for each situation. Show an example that reports only this diagnostic, then the corrected example.
- **What not to do:** the tempting workaround, if there is one.
- **Related:** links to other codes and to the guide.

`FOAM911` is reserved for a former check of lambda parameters. `FOAM223`, `FOAM908` and `FOAM926` are reserved for the former checks of the synchronous entry. Do not use these codes again.
