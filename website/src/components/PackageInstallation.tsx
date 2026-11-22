import type { ReactNode } from "react";
import { Admonition } from "@/src/design-system/Admonition";
import { CodeBlock } from "@/src/design-system/CodeBlock";
import { InlineCode } from "@/src/design-system/InlineCode";
import { InputChoiceTabs } from "./InputChoiceTabs";
import { Link } from "@/src/design-system/Link";
import { textLanguage } from "@/src/i18n/locale";
import { Rich } from "@/src/i18n/Rich";
import strings from "./PackageInstallation.strings";

interface PackageInstallationProps {
  readonly packageName?: string;
  readonly packagename?: string;
  readonly external?: boolean;
}

export function PackageInstallation({
  packageName,
  packagename,
  external,
}: PackageInstallationProps) {
  const name = packageName ?? packagename ?? "";
  const code = (children: ReactNode) => <InlineCode>{children}</InlineCode>;

  return (
    <>
      <InputChoiceTabs>
        <InputChoiceTabs.CLI>
          <CodeBlock>
            <code className="language-shell">{`dotnet add package ${name}`}</code>
          </CodeBlock>
        </InputChoiceTabs.CLI>
        <InputChoiceTabs.VisualStudio>
          <p {...textLanguage(strings.visualStudio)}>
            <Rich
              text={strings.visualStudio}
              values={{ name }}
              tags={{ code }}
            />
          </p>
          <p {...textLanguage(strings.learnMore)}>
            <Link href="https://docs.microsoft.com/nuget/quickstart/install-and-use-a-package-in-visual-studio#nuget-package-manager">
              {strings.learnMore}
            </Link>
          </p>
        </InputChoiceTabs.VisualStudio>
      </InputChoiceTabs>
      {!external && (
        <Admonition
          kind="warning"
          lang={textLanguage(strings.sameVersion).lang}
        >
          <Rich text={strings.sameVersion} tags={{ code }} />
        </Admonition>
      )}
    </>
  );
}
