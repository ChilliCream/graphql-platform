import { FoamHero } from "@/src/components/foam/FoamHero";
import {
  AgentSection,
  ErrorsSection,
  ExamplesSection,
  HostingSection,
  PlanSection,
  ProofSection,
  StartSection,
  StepsSection,
} from "@/src/components/foam/FoamSections";
import { PageStructuredData } from "@/src/components/PageStructuredData";
import { pageMetadata } from "@/src/helpers/pageMetadata";
import { toAbsoluteUrl } from "@/src/helpers/siteUrl";
import {
  ORGANIZATION_ID,
  schemaId,
  schemaRef,
} from "@/src/helpers/structuredData";

const PAGE = {
  title: "Foam: Business Logic the Compiler Checks",
  description:
    "Build .NET handlers from small steps with Foam. See each expected error in the result and catch missing permission checks at build time.",
  path: "/products/foam",
  keywords: [
    "typed errors C#",
    ".NET composition library",
    "compile-time checks C#",
    "Foam .NET",
  ],
} as const;

export const metadata = pageMetadata(PAGE);

const SOFTWARE_ID = schemaId(PAGE.path, "software");
const SOFTWARE = {
  "@type": "SoftwareSourceCode",
  "@id": SOFTWARE_ID,
  name: "Foam",
  description: PAGE.description,
  url: toAbsoluteUrl(PAGE.path),
  programmingLanguage: {
    "@type": "ComputerLanguage",
    name: "C#",
  },
  runtimePlatform: ".NET",
  creator: schemaRef(ORGANIZATION_ID),
  publisher: schemaRef(ORGANIZATION_ID),
} as const;

export default function FoamPage() {
  return (
    <>
      <PageStructuredData
        title={PAGE.title}
        description={PAGE.description}
        path={PAGE.path}
        pageType="ItemPage"
        breadcrumbs={[{ name: "Home", path: "/" }, { name: "Foam" }]}
        mainEntity={schemaRef(SOFTWARE_ID)}
        about={schemaRef(SOFTWARE_ID)}
        additionalNodes={[SOFTWARE]}
      />
      <div className="bg-cc-bg relative left-1/2 isolate -mt-26 -mb-18 w-screen -translate-x-1/2 overflow-hidden">
        <FoamHero />
        <StepsSection />
        <ErrorsSection />
        <ProofSection />
        <AgentSection />
        <ExamplesSection />
        <PlanSection />
        <HostingSection />
        <StartSection />
      </div>
    </>
  );
}
