import { BenchmarkPage } from "@/src/components/benchmarks/BenchmarkPage";
import { benchmarkMetadata } from "@/src/components/benchmarks/benchmarkMetadata";
import { BENCHMARK_SCENARIO_PATHS } from "@/src/components/benchmarks/benchmarkRoutes";

export const dynamic = "force-static";
export const metadata = {
  ...benchmarkMetadata(BENCHMARK_SCENARIO_PATHS.constant),
  robots: { index: false, follow: true },
};

export default function SyntheticBenchmarksPage() {
  return <BenchmarkPage initialScenario="constant" />;
}
