import history from "@/src/data/federation-benchmark-history.json";
import exampleReport from "@/src/data/federation-benchmark-report.json";
import {
  mergeHistoryGateways,
  mergeReportGateways,
  parseBenchmarkHistory,
  parseBenchmarkReport,
} from "@/src/helpers/benchmarkReport";

export const federationBenchmarks = mergeReportGateways(
  parseBenchmarkReport(JSON.stringify(exampleReport)),
);
export const federationBenchmarkHistory = mergeHistoryGateways(
  parseBenchmarkHistory(JSON.stringify(history)),
);
