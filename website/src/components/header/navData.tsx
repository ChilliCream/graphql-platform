import { GITHUB_REPO_URL } from "@/src/helpers/github";
import { BlogIcon } from "@/src/icons/Blog";
import { FUSION_ARTWORK, Fusion } from "@/src/icons/Fusion";
import { GitHubIcon } from "@/src/icons/GitHub";
import { HOT_CHOCOLATE_ARTWORK, HotChocolate } from "@/src/icons/HotChocolate";
import { LinkedInIcon } from "@/src/icons/LinkedIn";
import { MOCHA_ARTWORK, Mocha } from "@/src/icons/Mocha";
import {
  BuildingIcon,
  ClipboardCheckIcon,
  CloudIcon,
  ColumnsCompareIcon,
  CookieIcon,
  EnvelopeIcon,
  FileContractIcon,
  HandshakeAngleIcon,
  NetworkIcon,
  ScaleBalancedIcon,
  ServerIcon,
  ShoppingBagIcon,
  SparklesIcon,
  UserShieldIcon,
  WavePulseIcon,
} from "@/src/icons/NavIcons";
import { NITRO_ARTWORK, Nitro } from "@/src/icons/Nitro";
import type { ProductArtworkSize } from "@/src/icons/productArtwork";
import { RobotIcon } from "@/src/icons/RobotIcon";
import { SKILLS_ARTWORK, Skills } from "@/src/icons/Skills";
import { SlackIcon } from "@/src/icons/Slack";
import {
  STRAWBERRY_SHAKE_ARTWORK,
  StrawberryShake,
} from "@/src/icons/StrawberryShake";
import { VideoIcon } from "@/src/icons/Video";
import { XIcon } from "@/src/icons/X";
import { YouTubeIcon } from "@/src/icons/YouTube";
import type { ComponentType, SVGProps } from "react";
import strings from "./navData.strings";

const { items, groups, links } = strings;

export const TOOLS = {
  blog: "/blog",
  comparison: "/comparison",
  videos: "/videos",
  github: GITHUB_REPO_URL,
  linkedIn: "https://www.linkedin.com/company/chillicream",
  nitro: "https://nitro.chillicream.com",
  shop: "https://store.chillicream.com",
  slack: "https://slack.chillicream.com/",
  youtube: "https://www.youtube.com/c/ChilliCream",
  x: "https://x.com/Chilli_Cream",
};

export const CONTACT_HREF = "/services/support/contact";

type Icon = ComponentType<SVGProps<SVGSVGElement>>;

export interface SubLink {
  href: string;
  label: string;
  description?: string;
  icon?: Icon;
  /**
   * Intrinsic size of the icon artwork in sheet units (e.g. `NITRO_ARTWORK`).
   * Set it on product icons: the menu then sizes them all with one scale
   * factor, bottom-aligned, instead of forcing them into a square box.
   */
  iconSize?: ProductArtworkSize;
}

export interface SubGroup {
  title: string;
  links: SubLink[];
}

export interface NavItem {
  href: string;
  label: string;
  groups?: SubGroup[];
  panelWidth?: string;
  aside?: "blog" | "get-in-touch";
}

export const NAV_ITEMS: NavItem[] = [
  {
    href: "/platform",
    label: items.platform,
    panelWidth: "w-[820px]",
    aside: "blog",
    groups: [
      {
        title: groups.platform,
        links: [
          {
            href: "/platform/analytics",
            ...links.analytics,
            icon: WavePulseIcon,
          },
          {
            href: "/platform/release-safety",
            ...links.releaseSafety,
            icon: SparklesIcon,
          },
          {
            href: "/platform/agentic-coding",
            ...links.agenticDevelopment,
            icon: RobotIcon,
          },
          {
            href: "/platform/graphql-federation",
            ...links.graphqlFederation,
            icon: NetworkIcon,
          },
          {
            href: "/platform/ecosystem",
            ...links.ecosystem,
            icon: CloudIcon,
          },
        ],
      },
      {
        title: groups.products,
        links: [
          {
            href: "/products/nitro",
            ...links.nitro,
            icon: Nitro,
            iconSize: NITRO_ARTWORK,
          },
          {
            href: "/products/fusion",
            ...links.fusion,
            icon: Fusion,
            iconSize: FUSION_ARTWORK,
          },
          {
            href: "/products/mocha",
            ...links.mocha,
            icon: Mocha,
            iconSize: MOCHA_ARTWORK,
          },
        ],
      },
    ],
  },
  {
    href: "/services",
    label: items.services,
    panelWidth: "w-[780px]",
    aside: "get-in-touch",
    groups: [
      {
        title: groups.services,
        links: [
          {
            href: "/services/advisory",
            ...links.advisory,
            icon: HandshakeAngleIcon,
          },
          {
            href: "/services/support",
            ...links.support,
            icon: ServerIcon,
          },
          {
            href: "/services/training",
            ...links.training,
            icon: BuildingIcon,
          },
        ],
      },
    ],
  },
  {
    href: "/docs",
    label: items.developers,
    panelWidth: "w-[840px]",
    aside: "blog",
    groups: [
      {
        title: groups.documentation,
        links: [
          {
            href: "/docs/hotchocolate",
            ...links.hotChocolateDocs,
            icon: HotChocolate,
            iconSize: HOT_CHOCOLATE_ARTWORK,
          },
          {
            href: "/docs/strawberryshake",
            ...links.strawberryShakeDocs,
            icon: StrawberryShake,
            iconSize: STRAWBERRY_SHAKE_ARTWORK,
          },
          {
            href: "/docs/mocha",
            ...links.mochaDocs,
            icon: Mocha,
            iconSize: MOCHA_ARTWORK,
          },
          {
            href: "/docs/fusion",
            ...links.fusionDocs,
            icon: Fusion,
            iconSize: FUSION_ARTWORK,
          },
          {
            href: "/docs/nitro",
            ...links.nitroDocs,
            icon: Nitro,
            iconSize: NITRO_ARTWORK,
          },
          {
            href: "/docs/skills",
            ...links.skillsDocs,
            icon: Skills,
            iconSize: SKILLS_ARTWORK,
          },
        ],
      },
      {
        title: groups.resources,
        links: [
          { href: TOOLS.blog, ...links.blog, icon: BlogIcon },
          { href: TOOLS.videos, ...links.videos, icon: VideoIcon },
          {
            href: TOOLS.comparison,
            ...links.comparison,
            icon: ColumnsCompareIcon,
          },
          { href: TOOLS.github, ...links.github, icon: GitHubIcon },
          { href: TOOLS.slack, ...links.slack, icon: SlackIcon },
          { href: TOOLS.youtube, ...links.youtube, icon: YouTubeIcon },
          { href: TOOLS.x, ...links.x, icon: XIcon },
          { href: TOOLS.linkedIn, ...links.linkedIn, icon: LinkedInIcon },
        ],
      },
    ],
  },
  {
    href: "/resources",
    label: items.company,
    panelWidth: "w-[760px]",
    aside: "get-in-touch",
    groups: [
      {
        title: groups.company,
        links: [
          {
            href: "/services/support/contact",
            ...links.contact,
            icon: EnvelopeIcon,
          },
          { href: TOOLS.shop, ...links.shop, icon: ShoppingBagIcon },
          {
            href: "/legal/acceptable-use-policy",
            ...links.acceptableUsePolicy,
            icon: ClipboardCheckIcon,
          },
          {
            href: "/legal/cookie-policy",
            ...links.cookiePolicy,
            icon: CookieIcon,
          },
          {
            href: "/legal/privacy-policy",
            ...links.privacyPolicy,
            icon: UserShieldIcon,
          },
          {
            href: "/legal/terms-of-service",
            ...links.termsOfService,
            icon: FileContractIcon,
          },
          {
            href: "/licensing/chillicream-license",
            ...links.license,
            icon: ScaleBalancedIcon,
          },
        ],
      },
    ],
  },
  { href: "/pricing", label: items.pricing },
  { href: "/help", label: items.help },
];

export const MOBILE_ITEMS = NAV_ITEMS.map((i) => ({
  href: i.href,
  label: i.label,
}));
