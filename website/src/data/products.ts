export type Product = {
  slug: string;
  title: string;
  description: string;
};

export const PRODUCTS: readonly Product[] = [
  {
    slug: "nitro",
    title: "Nitro",
    description: "Observability and governance for APIs",
  },
  {
    slug: "hotchocolate",
    title: "Hot Chocolate",
    description: "GraphQL Server for .NET",
  },
  {
    slug: "fusion",
    title: "Fusion",
    description: "GraphQL Federation Router",
  },
  {
    slug: "strawberryshake",
    title: "Strawberry Shake",
    description: "GraphQL Client for .NET",
  },
  {
    slug: "mocha",
    title: "Mocha",
    description: "Messaging Bus for .NET",
  },
  {
    slug: "foam",
    title: "Foam",
    description: "Checked Business Logic for .NET",
  },
  {
    slug: "skills",
    title: "Skills",
    description: "Agent Skills CLI for .NET",
  },
];
