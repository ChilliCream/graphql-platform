import { schemaId, type JsonLdNode } from "@/src/helpers/structuredData";
import { toAbsoluteUrl } from "@/src/helpers/siteUrl";
import {
  IMAGE_PLACEHOLDER_SRC,
  reachableImageSrc,
} from "@/src/image-optimization/manifest";
import strings from "./authors.strings";

export interface AuthorProfile {
  readonly slug: string;
  readonly name: string;
  readonly bio: string;
  readonly externalUrl: string;
  readonly imageUrl: string;
  readonly profileLinks: readonly AuthorProfileLink[];
}

export interface AuthorProfileLink {
  readonly provider: "github" | "linkedin" | "x";
  readonly url: string;
}

export const AUTHORS_PATH = "/authors";

/**
 * The authors currently named in blog frontmatter. Keep this list limited to
 * identities that already have a matching public profile URL in the content.
 */
export const AUTHOR_PROFILES = [
  {
    slug: "glen",
    name: "Glen",
    bio: strings.glen.bio,
    externalUrl: "https://github.com/glen-84",
    imageUrl: reachableImageSrc(
      "https://avatars.githubusercontent.com/u/261509?v=4",
    ),
    profileLinks: [{ provider: "github", url: "https://github.com/glen-84" }],
  },
  {
    slug: "michael-staib",
    name: "Michael Staib",
    bio: strings["michael-staib"].bio,
    externalUrl: "https://github.com/michaelstaib",
    imageUrl: reachableImageSrc(
      "https://avatars1.githubusercontent.com/u/9714350?s=100&v=4",
    ),
    profileLinks: [
      { provider: "github", url: "https://github.com/michaelstaib" },
      {
        provider: "linkedin",
        url: "https://www.linkedin.com/in/michael-staib-31519571",
      },
      { provider: "x", url: "https://x.com/michael_staib" },
    ],
  },
  {
    slug: "pascal-senn",
    name: "Pascal Senn",
    bio: strings["pascal-senn"].bio,
    externalUrl: "https://github.com/pascalsenn",
    imageUrl: reachableImageSrc(
      "https://avatars.githubusercontent.com/u/14233220?v=4",
    ),
    profileLinks: [
      { provider: "github", url: "https://github.com/pascalsenn" },
      {
        provider: "linkedin",
        url: "https://www.linkedin.com/in/pascal-senn-90899a15a",
      },
      { provider: "x", url: "https://x.com/Pascal_Senn" },
    ],
  },
  {
    slug: "rafael-staib",
    name: "Rafael Staib",
    bio: strings["rafael-staib"].bio,
    externalUrl: "https://github.com/rstaib",
    imageUrl: reachableImageSrc(
      "https://avatars0.githubusercontent.com/u/4325318?s=100&v=4",
    ),
    profileLinks: [
      { provider: "github", url: "https://github.com/rstaib" },
      {
        provider: "linkedin",
        url: "https://www.linkedin.com/in/rafaelstaib",
      },
    ],
  },
  {
    slug: "salome-ruckstuhl",
    name: "Salome Ruckstuhl",
    bio: strings["salome-ruckstuhl"].bio,
    externalUrl: "https://github.com/sal-ome",
    imageUrl: reachableImageSrc(
      "https://avatars.githubusercontent.com/u/67280421?v=4",
    ),
    profileLinks: [
      { provider: "github", url: "https://github.com/sal-ome" },
      {
        provider: "linkedin",
        url: "https://www.linkedin.com/in/salome-ruckstuhl",
      },
    ],
  },
  {
    slug: "tobias-tengler",
    name: "Tobias Tengler",
    bio: strings["tobias-tengler"].bio,
    externalUrl: "https://github.com/tobias-tengler",
    imageUrl: reachableImageSrc(
      "https://avatars.githubusercontent.com/u/45513122?v=4",
    ),
    profileLinks: [
      { provider: "github", url: "https://github.com/tobias-tengler" },
      {
        provider: "linkedin",
        url: "https://www.linkedin.com/in/tobiastengler",
      },
      { provider: "x", url: "https://x.com/tobiastengler" },
    ],
  },
] as const satisfies readonly AuthorProfile[];

export function authorPageUrl(author: AuthorProfile): string {
  return `${AUTHORS_PATH}/${author.slug}`;
}

export function authorPersonId(author: AuthorProfile): string {
  return schemaId(authorPageUrl(author), "person");
}

export function findAuthorProfile(
  name: string | null,
  externalUrl: string | null,
): AuthorProfile | null {
  if (!name || !externalUrl) {
    return null;
  }

  return (
    AUTHOR_PROFILES.find(
      (author) => author.name === name && author.externalUrl === externalUrl,
    ) ?? null
  );
}

export function createAuthorPersonNode(author: AuthorProfile): JsonLdNode {
  return {
    "@type": "Person",
    "@id": authorPersonId(author),
    name: author.name,
    description: author.bio,
    url: toAbsoluteUrl(authorPageUrl(author)),
    ...(author.imageUrl === IMAGE_PLACEHOLDER_SRC
      ? {}
      : { image: toAbsoluteUrl(author.imageUrl) }),
    sameAs: author.profileLinks.map(({ url }) => url),
  };
}
