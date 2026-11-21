import type { Metadata } from "next";
import {
  BENCHMARK_DATA,
  BENCHMARK_PAGE,
} from "@/src/components/benchmarks/benchmarkRoutes";
import { benchmarkPageDescription } from "@/src/components/benchmarks/benchmarkView";
import { federationBenchmarks } from "@/src/data/federationBenchmarks";
import { pageMetadata } from "@/src/helpers/pageMetadata";

/**
 * Returns the metadata of the benchmark page rendered at `routePath`,
 * including alternate links to the published JSON data. Every variant
 * consolidates to the main benchmark page.
 */
export function benchmarkMetadata(routePath: string): Metadata {
  const metadata = pageMetadata({
    ...BENCHMARK_PAGE,
    path: routePath,
    canonicalPath: BENCHMARK_PAGE.path,
    description: benchmarkPageDescription(federationBenchmarks),
  });
  return {
    ...metadata,
    alternates: {
      ...metadata.alternates,
      types: {
        "application/json": Object.values(BENCHMARK_DATA).map((file) => ({
          url: file.path,
          title: file.title,
        })),
      },
    },
  };
}
