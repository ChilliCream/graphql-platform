import type { MDXComponents } from "mdx/types";
import { Admonition } from "@/src/design-system/Admonition";
import { CodeBlock } from "@/src/design-system/CodeBlock";
import { CodeStep } from "@/src/design-system/CodeStep";
import { Divider } from "@/src/design-system/Divider";
import { InlineCode } from "@/src/design-system/InlineCode";
import { Link } from "@/src/design-system/Link";
import { List, ListItem } from "@/src/design-system/List";
import { Picture } from "@/src/design-system/Picture";
import { Quote } from "@/src/design-system/Quote";
import { Tab, Tabs } from "@/src/design-system/Tabs";
import { ApiChoiceTabs } from "@/src/design-system/ApiChoiceTabs";
import { InputChoiceTabs } from "@/src/components/InputChoiceTabs";
import { PipelineChoiceTabs } from "@/src/components/PipelineChoiceTabs";
import {
  Code,
  ExampleCode,
  ExampleTabs,
  Implementation,
  Schema,
} from "@/src/components/ExampleTabs";
import {
  CSharp,
  LanguageTabs,
  TypeScript,
} from "@/src/components/LanguageTabs";
import { AgentPrompt } from "@/src/components/AgentPrompt";
import { CodeComparison } from "@/src/components/CodeComparison";
import { Do, DoDont, DoLabel, Dont, DontLabel } from "@/src/components/DoDont";
import { FeatureStatus } from "@/src/components/FeatureStatus";
import { MigrationGuideCard } from "@/src/components/MigrationGuideCard";
import { FoamVisual } from "@/src/components/foam/FoamVisual";
import { FoamWalkthrough } from "@/src/components/foam/FoamWalkthrough";
import { PlanExplorer } from "@/src/components/foam/PlanExplorer";
import { SyntaxPanel, SyntaxTabs } from "@/src/components/foam/SyntaxTabs";
import { MochaVisual } from "@/src/components/MochaVisual";
import { MochaTopologyVisualization } from "@/src/components/MochaTopologyVisualization";
import { FusionMemoryPressureChart } from "@/src/components/FusionMemoryPressureChart";
import { FusionSubscriptionsDiagram } from "@/src/components/FusionSubscriptionsDiagram";
import { BuildCacheVisual } from "@/src/components/BuildCacheVisual";
import { FusionThroughputChart } from "@/src/components/FusionThroughputChart";
import { DocHeading } from "@/src/components/DocHeading";
import { PackageInstallation } from "@/src/components/PackageInstallation";
import { PhotoGrid } from "@/src/components/PhotoGrid";
import { YouTubeVideo } from "@/src/components/YouTubeVideo";
import { detectAdmonition } from "@/src/helpers/detectAdmonition";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeaderCell,
  TableRow,
} from "@/src/design-system/Table";
import { Typography } from "@/src/design-system/Typography";

const components: MDXComponents = {
  h1: (props) => <DocHeading variant="h1" {...props} />,
  h2: (props) => <DocHeading variant="h2" {...props} />,
  h3: (props) => <DocHeading variant="h3" {...props} />,
  h4: (props) => <DocHeading variant="h4" {...props} />,
  h5: (props) => <DocHeading variant="h5" {...props} />,
  h6: (props) => <DocHeading variant="h6" {...props} />,

  p: (props) => <Typography variant="body" {...props} />,
  strong: (props) => <Typography variant="strong" {...props} />,
  em: (props) => <Typography variant="em" {...props} />,
  del: (props) => <Typography variant="del" {...props} />,

  a: Link,
  code: InlineCode,
  hr: Divider,

  ul: (props) => <List {...props} />,
  ol: (props) => <List ordered {...props} />,
  li: ListItem,

  blockquote: ({ children, ...props }) => {
    const alert = detectAdmonition(children);
    if (alert) {
      return <Admonition kind={alert.kind}>{alert.body}</Admonition>;
    }
    return <Quote {...props}>{children}</Quote>;
  },
  pre: CodeBlock,

  table: (props) => <Table alternating {...props} />,
  thead: TableHead,
  tbody: TableBody,
  tr: TableRow,
  th: TableHeaderCell,
  td: TableCell,

  img: (props) => (
    <Picture
      {...props}
      className={`my-6 max-w-full rounded-md ${props.className ?? ""}`.trim()}
      sizes="(max-width: 768px) 100vw, 1024px"
    />
  ),

  CodeStep,
  AgentPrompt,
  CodeComparison,
  DoDont,
  Do,
  Dont,
  DoLabel,
  DontLabel,
  FeatureStatus,
  MigrationGuideCard,
  FoamVisual,
  FoamWalkthrough,
  FoamPlan: PlanExplorer,
  SyntaxTabs,
  Linq: (props) => <SyntaxPanel {...props} syntax="linq" />,
  Fluent: (props) => <SyntaxPanel {...props} syntax="fluent" />,
  MochaVisual,
  Tabs,
  Tab,
  YouTubeVideo,
  MochaTopologyVisualization,
  FusionMemoryPressureChart,
  FusionSubscriptionsDiagram,
  BuildCacheVisual,
  FusionThroughputChart,
  PhotoGrid,

  // TODO: Replace these with proper components
  ApiChoiceTabs,
  InputChoiceTabs,
  PipelineChoiceTabs,
  ExampleTabs,
  // Component identity is not stable across the RSC/client boundary. Give the
  // marker elements a serializable discriminator for ExampleTabs to inspect.
  Implementation: (props) => (
    <Implementation {...props} exampleTab="implementation" />
  ),
  Code: (props) => <Code {...props} exampleTab="code" />,
  ExampleCode: (props) => <ExampleCode {...props} exampleTab="code" />,
  Schema: (props) => <Schema {...props} exampleTab="schema" />,
  LanguageTabs,
  // Same RSC/client identity caveat as above: give the language marker
  // elements a serializable discriminator for LanguageTabs to inspect.
  CSharp: (props) => <CSharp {...props} languageTab="csharp" />,
  TypeScript: (props) => <TypeScript {...props} languageTab="typescript" />,
  PackageInstallation,
};

export function useMDXComponents(): MDXComponents {
  return components;
}
