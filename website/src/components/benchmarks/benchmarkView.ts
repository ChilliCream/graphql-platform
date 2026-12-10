import {
  BENCHMARK_REPOSITORY,
  BENCHMARK_FUSION_URL,
  benchmarkRunId,
  benchmarkVariants,
  formatPlatform,
  decisiveFeatures,
  formatPlatformTag,
  isPreview,
  variantName,
  type BenchmarkCatalogEntry,
  type BenchmarkHistoryScenario,
  type BenchmarkHistoryVersion,
  type BenchmarkReport,
  type BenchmarkScenario,
  type BenchmarkVariantResult,
  type BenchmarkCompletedVariantResult,
  type Composition,
  type ScenarioId,
} from "@/src/helpers/benchmarkReport";

/** Display names for each scenario, in page order. */
export const SCENARIO_INFO: Readonly<
  Record<ScenarioId, { readonly name: string }>
> = {
  "constant-latency": { name: "Real-world" },
  constant: { name: "Synthetic" },
  burst: { name: "Burst traffic" },
};

const SCENARIO_ORDER = Object.keys(SCENARIO_INFO);

/** The fixed load profile of each scenario that the report does not record. */
export const SCENARIO_LOAD: Readonly<Record<ScenarioId, string>> = {
  "constant-latency":
    "50 virtual users run the GraphQL operation for 120 seconds. Subgraph requests have 4 ms of simulated downstream I/O.",
  constant:
    "50 virtual users run the GraphQL operation for 120 seconds. Subgraph requests have no simulated I/O, so the result leans on router overhead.",
  burst:
    "Load holds at 50 virtual users for 10 seconds, ramps to 500 over 40 seconds, then drops back to 50 over 10 seconds. Subgraph requests have no simulated I/O.",
};

/** Returns how requests per second is measured in a scenario when it differs from a steady load, or undefined. */
export const throughputNote = (scenario: BenchmarkScenario) =>
  scenario.id === "burst"
    ? `In this scenario it is the average over the whole run, not the rate at ${scenario.config.virtualUsers ?? "peak"} virtual users.`
    : undefined;

/** The composition families, in table order, with a one-sentence description each. */
export const COMPOSITION_GROUPS = [
  {
    id: "composite-schema",
    name: "GraphQL Federation specification",
    shortName: "GraphQL Federation",
    description:
      "An open standard for GraphQL federation, developed in the open under the GraphQL Foundation, with engineers from Apollo, ChilliCream, Netflix, The Guild, WunderGraph and others.",
  },
  {
    id: "apollo-federation",
    name: "Apollo Federation",
    shortName: "Apollo Federation",
    description:
      "A GraphQL federation approach popularized by Apollo and since adopted by other vendors.",
  },
] as const satisfies readonly {
  id: Composition;
  name: string;
  /** The name used inside sentences, such as "the fastest GraphQL Federation router". */
  shortName: string;
  description: string;
}[];

/** Returns the report scenarios in page order. */
export function orderedScenarios(
  report: BenchmarkReport,
): readonly BenchmarkScenario[] {
  return report.scenarios.toSorted(
    (a, b) => SCENARIO_ORDER.indexOf(a.id) - SCENARIO_ORDER.indexOf(b.id),
  );
}

/** Returns the scenario that is selected first: the real-world scenario, or the first one in page order. */
export function defaultScenarioId(
  scenarios: readonly BenchmarkScenario[],
): ScenarioId | undefined {
  return (
    scenarios.find((scenario) => scenario.id === "constant-latency")?.id ??
    scenarios[0]?.id
  );
}

/** The default line colors of the history chart, in catalog order. */
export const SERIES_COLORS = [
  "#5ba8fc",
  "#82fa2a",
  "#ce8703",
  "#26f4fd",
  "#b274a3",
  "#fcae93",
  "#b64efd",
  "#5a9e6e",
  "#c1b531",
  "#86cdff",
  "#8f79dc",
  "#ebd88a",
  "#3bfbb8",
  "#c796d2",
  "#27d271",
  "#6ad6b0",
  "#abd72e",
  "#fca2df",
  "#fc6efb",
  "#e83ccb",
  "#05b047",
  "#44b2aa",
  "#83b478",
  "#68ec6c",
  "#5dcbd1",
  "#81e7d3",
  "#d080e2",
  "#b570fd",
  "#ecb166",
  "#db56e8",
] as const;

/** The measurements of one run that the history chart can plot. */
export interface HistoryValues {
  /** The median requests per second. */
  readonly rps: number;
  /** The peak memory in MiB to one decimal, absent when the run did not record it. */
  readonly memory?: number;
  /** The average CPU utilization in percent, absent when the run did not record it. */
  readonly cpu?: number;
}

/** A measurement that the history chart can plot. */
export type HistoryMetric = keyof HistoryValues;

const compactNumber = new Intl.NumberFormat("en-US", {
  notation: "compact",
  maximumFractionDigits: 1,
});

const tickNumber = new Intl.NumberFormat("en-US", {
  maximumFractionDigits: 1,
});

/** The display texts and formats of each history metric, the default first. `unit` follows a formatted value. */
export const HISTORY_METRICS = {
  rps: {
    label: "Throughput",
    title: "Median throughput over time",
    quantity: "median requests per second",
    unit: "requests/s",
    lowerIsBetter: false,
    format: (value: number) => formatNumber(value),
    formatTick: (value: number) => compactNumber.format(value),
  },
  memory: {
    label: "Peak memory",
    title: "Peak memory over time",
    quantity: "peak router memory in MiB",
    unit: "MiB",
    lowerIsBetter: true,
    format: (value: number) => formatNumber(value),
    formatTick: (value: number) => tickNumber.format(value),
  },
  cpu: {
    label: "Average CPU",
    title: "Average CPU over time",
    quantity: "average router CPU utilization",
    unit: "CPU",
    lowerIsBetter: true,
    format: (value: number) => `${value.toFixed(2)}%`,
    formatTick: (value: number) => `${tickNumber.format(value)}%`,
  },
} as const satisfies Record<
  HistoryMetric,
  {
    /** The name in the metric menu. */
    label: string;
    title: string;
    /** The plotted quantity inside a sentence, such as "median requests per second". */
    quantity: string;
    unit: string;
    /** Whether a decrease is an improvement. */
    lowerIsBetter: boolean;
    format: (value: number) => string;
    formatTick: (value: number) => string;
  }
>;

/** One benchmark run in the history chart. */
export interface HistoryPoint extends HistoryValues {
  readonly timestamp: number;
  readonly runNumber: number;
  readonly runtime: string;
  readonly version: string;
  /** Whether the run's execution failed. */
  readonly failed: boolean;
  /** The number of measured runs that completed. */
  readonly completedRuns: number;
  readonly measuredRuns: number | undefined;
}

/** One variant's line in the history chart. */
export interface HistorySeries {
  readonly id: string;
  readonly name: string;
  readonly runtime: string;
  readonly composition: Composition;
  /** Whether the newest version is a preview. */
  readonly preview: boolean;
  readonly color: string;
  /** Whether the line is dashed because the palette ran out of colors. */
  readonly dashed: boolean;
  /** Runs on up to 40 shared sample dates, plus each series' endpoints and every failed run, oldest first. */
  readonly points: readonly HistoryPoint[];
}

/** A run whose subgraph framework or runtime differs from the run before it in name, major or minor version. */
export interface SubgraphChange {
  readonly timestamp: number;
  /** Each framework or runtime that changed, from its name and version before to its version after, or to its name and version after when the name changed. */
  readonly components: readonly {
    readonly from: string;
    readonly to: string;
  }[];
}

const runDate = (version: BenchmarkHistoryVersion) =>
  Date.parse(version.run.completedAt ?? version.run.startedAt!);

const subgraphComponents = ({
  framework,
  platform,
}: BenchmarkHistoryVersion["subgraphs"]) => [
  { name: framework.name, version: framework.version },
  {
    name: platform.runtime?.name ?? platform.language.name,
    version: platform.runtime?.version,
  },
];

const minorVersion = (version: string | undefined) =>
  version?.split(/[.+-]/).slice(0, 2).join(".");

const componentLabel = ({
  name,
  version,
}: {
  name: string;
  version?: string;
}) => (version ? `${name} ${version}` : name);

/** Returns the runs of a scenario whose subgraph framework or runtime differs from the run before it in name, major or minor version, oldest first. */
export function subgraphChanges(
  scenario: BenchmarkHistoryScenario,
): readonly SubgraphChange[] {
  const runs = new Map(
    scenario.variants.flatMap(({ results }) =>
      results.map((result) => [runDate(result), result.subgraphs] as const),
    ),
  );
  const dates = [...runs.keys()].toSorted((a, b) => a - b);
  return dates.slice(1).flatMap((timestamp, index) => {
    const before = subgraphComponents(runs.get(dates[index])!);
    const components = subgraphComponents(runs.get(timestamp)!).flatMap(
      (after, component) => {
        const from = before[component];
        if (
          from.name === after.name &&
          minorVersion(from.version) === minorVersion(after.version)
        ) {
          return [];
        }
        return {
          from: componentLabel(from),
          to:
            from.name === after.name && after.version
              ? after.version
              : componentLabel(after),
        };
      },
    );
    return components.length > 0 ? [{ timestamp, components }] : [];
  });
}

/** Returns one series per variant with its dated runs. Series that share a name and runtime are told apart by their newest major version, except that a released series keeps its name next to a preview. */
export function historySeries(
  scenario: BenchmarkHistoryScenario,
  variants: ReadonlyMap<string, BenchmarkCatalogEntry>,
  colors: readonly string[] = SERIES_COLORS,
): readonly HistorySeries[] {
  const catalogOrder = [...variants.keys()];
  const decisive = decisiveFeatures(variants);
  const histories = scenario.variants.map((history) => ({
    history,
    versions: history.results.toSorted((a, b) => runDate(a) - runDate(b)),
  }));
  const dates = [
    ...new Set(histories.flatMap(({ versions }) => versions.map(runDate))),
  ].toSorted((a, b) => a - b);
  const count = Math.min(dates.length, 40);
  const sampledDates = new Set([
    ...Array.from(
      { length: count },
      (_, sample) =>
        dates[Math.round((sample * (dates.length - 1)) / (count - 1 || 1))],
    ),
    ...histories.flatMap(({ versions }) =>
      versions.length > 0
        ? [runDate(versions[0]), runDate(versions.at(-1)!)]
        : [],
    ),
  ]);
  const series = histories.flatMap(({ history, versions }) => {
    const entry = variants.get(history.variant)!;
    const features = decisive.get(history.variant)!;
    if (versions.length === 0) {
      return [];
    }
    const sampled = versions.filter(
      (version) =>
        version.status === "failed" || sampledDates.has(runDate(version)),
    );
    const colorIndex = catalogOrder.indexOf(history.variant);
    return {
      id: history.variant,
      name: variantName(entry),
      runtime: formatPlatformTag(versions.at(-1)!.platform, features),
      composition: entry.variant.composition,
      preview: isPreview(entry.variant),
      color: colors[colorIndex % colors.length],
      dashed: colorIndex >= colors.length,
      points: sampled.map((version) => ({
        timestamp: runDate(version),
        runNumber: version.run.number,
        runtime: formatPlatformTag(
          version.platform,
          features.filter((feature) =>
            version.platform.features?.some((own) => own.id === feature.id),
          ),
        ),
        version: version.version,
        rps: version.throughput.medianRps,
        ...(version.memory
          ? { memory: Math.round(version.memory.peakRssKiB / 102.4) / 10 }
          : {}),
        ...(version.cpu ? { cpu: version.cpu.avgUtilizationPercent } : {}),
        failed: version.status === "failed",
        completedRuns: version.throughput.runsRps!.length,
        measuredRuns: version.measuredRuns,
      })),
    };
  });
  return series.map((item) =>
    series.some(
      (other) =>
        other !== item &&
        (item.preview || !other.preview) &&
        other.composition === item.composition &&
        other.name === item.name &&
        other.runtime === item.runtime,
    )
      ? {
          ...item,
          name: `${item.name} ${item.points.at(-1)!.version.split(".")[0]}.x`,
        }
      : item,
  );
}

/** Returns equally spaced positions for recorded runs, and for a time between two recorded runs a position between theirs in proportion to the time. A single run is centered. */
export function historyTimeScale(values: readonly number[]) {
  const dates = [...new Set(values)].toSorted((a, b) => a - b);
  const positions = new Map(dates.map((date, index) => [date, index]));
  const position = (value: number) => {
    const index = positions.get(value);
    if (index !== undefined) {
      return index;
    }
    const next = dates.findIndex((date) => date > value);
    return (
      next - 1 + (value - dates[next - 1]) / (dates[next] - dates[next - 1])
    );
  };
  return {
    ticks: dates,
    x: (value: number) =>
      dates.length < 2 ? 50 : (position(value) / (dates.length - 1)) * 100,
  };
}

export const formatHistoryDate = (timestamp: number, includeYear = false) =>
  new Intl.DateTimeFormat("en-GB", {
    day: "numeric",
    month: "short",
    year: includeYear ? "numeric" : undefined,
    timeZone: "UTC",
  }).format(timestamp);

/** The narrowest history chart plot in pixels, on the narrowest supported screen. */
const MIN_PLOT_WIDTH = 200;

/** Returns the sorted run dates and, for each interval in runs between date labels, the whole plot widths in pixels at which it is the smallest interval whose labels fit, from `minWidth` up to but excluding `maxWidth`. Plots narrower than the narrowest supported plot use the interval that fits it. */
export function historyDateIntervals(values: readonly number[]) {
  const dates = [...new Set(values)].toSorted((a, b) => a - b);
  if (dates.length < 2) {
    return { dates, intervals: [] };
  }
  const includeYear =
    new Date(dates[0]).getUTCFullYear() !==
    new Date(dates.at(-1)!).getUTCFullYear();
  const labelWidth = includeYear ? 90 : 52;
  const space = (labelWidth * 1.5 + 16) * (dates.length - 1);
  const count = Math.min(dates.length - 1, Math.ceil(space / MIN_PLOT_WIDTH));
  return {
    dates,
    intervals: Array.from({ length: count }, (_, index) => ({
      runs: index + 1,
      minWidth: index === count - 1 ? 0 : Math.round(space / (index + 1)),
      maxWidth: index === 0 ? Infinity : Math.round(space / index),
    })),
  };
}

const MAX_TICKS = 6;

const tickCount = (min: number, max: number, step: number) =>
  Math.floor(max / step) - Math.ceil(min / step) + 1;

const tickStep = (min: number, max: number) => {
  const magnitude = 10 ** Math.floor(Math.log10((max - min) / MAX_TICKS));
  return [1, 2, 2.5, 5, 10, 20]
    .map((nice) => nice * magnitude)
    .find((step) => tickCount(min, max, step) <= MAX_TICKS)!;
};

/** Returns the domain of an axis that fits the values with a small margin, the at most six rounded ticks within it, and a function mapping a value to its position, 0 at the top and 100 at the bottom. The domain starts at 0 when the values come within a quarter of its height of 0, and values that vary by less than a tenth of the highest are centered in a domain of that height. */
export const historyScale = (values: readonly number[]) => {
  const low = Math.min(...values);
  const high = Math.max(...values);
  const span = Math.max(high - low, high * 0.1, 1);
  const margin = (span - (high - low)) / 2 + span * 0.05;
  const max = high + margin;
  const lowest = low - margin;
  const min = lowest < (max - lowest) / 4 ? 0 : lowest;
  const step = tickStep(min, max);
  const first = Math.ceil(min / step);
  const ticks = Array.from(
    { length: tickCount(min, max, step) },
    (_, index) => (first + index) * step,
  );
  return {
    domain: [min, max] as const,
    ticks,
    y: (value: number) => (1 - (value - min) / (max - min)) * 100,
  };
};

/** Returns the newest point of a series without a failed execution, or undefined when every run failed. */
export const latestCompletedPoint = (series: HistorySeries) =>
  series.points.findLast((point) => !point.failed);

/** Returns the relative change of `metric` from a series' oldest to newest run without a failed execution that recorded it, with the versions of both runs, or undefined for fewer than two such runs. */
export const seriesChange = (series: HistorySeries, metric: HistoryMetric) => {
  const completed = series.points.filter(
    (point) => !point.failed && point[metric] !== undefined,
  );
  if (completed.length < 2) {
    return undefined;
  }
  const first = completed[0];
  const last = completed.at(-1)!;
  const from = first[metric]!;
  return from > 0
    ? {
        value: (last[metric]! - from) / from,
        from: first.version,
        to: last.version,
      }
    : undefined;
};

/** Formats a relative change as an unsigned percentage with one decimal. */
export const formatChange = (value: number) =>
  `${Math.abs(value * 100).toFixed(1)}%`;

/** A result with throughput and request measurements: a completed result, or a failed one that recorded runs. */
export type BenchmarkMeasuredVariantResult = BenchmarkVariantResult &
  Pick<BenchmarkCompletedVariantResult, "throughput" | "requests">;

/** Returns whether a result has throughput and request measurements. */
export const isMeasured = (
  row: BenchmarkVariantResult,
): row is BenchmarkMeasuredVariantResult =>
  row.throughput !== undefined && row.requests !== undefined;

/** Returns whether every request of a result succeeded. */
export const isReliable = (
  row: BenchmarkVariantResult,
): row is BenchmarkCompletedVariantResult =>
  row.status === "complete" &&
  row.requests.total > 0 &&
  row.requests.successful === row.requests.total;

/** One composition table of a scenario. */
export interface ResultsGroup {
  readonly id: Composition;
  readonly name: string;
  readonly shortName: string;
  readonly description: string;
  readonly rows: readonly BenchmarkVariantResult[];
  /** The highest median throughput in the table, used to scale its bars. */
  readonly maxRps: number;
  /** The highest median throughput without failed requests, or 0 when every row failed. */
  readonly winnerRps: number;
}

/** Returns whether a row is the highlighted winner of its table. */
export const isWinner = (row: BenchmarkVariantResult, group: ResultsGroup) =>
  isReliable(row) && row.throughput.medianRps === group.winnerRps;

const scenarioRows = (scenario: Pick<BenchmarkScenario, "results">) =>
  scenario.results.flatMap((result) => result.variants);

/** Includes all previews and other gateways; stable Fusion variants must use Native AOT on .NET 11. */
export function isShownVariant({ gateway, variant }: BenchmarkCatalogEntry) {
  return (
    gateway.id !== "fusion" ||
    isPreview(variant) ||
    (variant.platform.runtime?.version?.split(".")[0] === "11" &&
      (variant.platform.features ?? []).some((feature) => feature.id === "aot"))
  );
}

/** Returns the ids of the gateways with at least one variant that is not a preview. */
export function releasedGateways(
  variants: ReadonlyMap<string, BenchmarkCatalogEntry>,
): ReadonlySet<string> {
  return new Set(
    [...variants.values()]
      .filter(({ variant }) => !isPreview(variant))
      .map(({ gateway }) => gateway.id),
  );
}

/** Returns the names of the gateways that have had a stable release without a trailing Router or Gateway, Fusion first, and whether the report contains other gateways. */
export function releasedGatewayNames(report: BenchmarkReport): {
  readonly names: readonly string[];
  readonly others: boolean;
} {
  const released = releasedGateways(benchmarkVariants(report));
  const named = report.gateways
    .filter((gateway) => released.has(gateway.id))
    .toSorted((a, b) => Number(b.id === "fusion") - Number(a.id === "fusion"));
  return {
    names: [
      ...new Set(
        named.map((gateway) =>
          gateway.name.replace(/\s+(Router|Gateway)$/, ""),
        ),
      ),
    ],
    others: named.length < report.gateways.length,
  };
}

/** Returns the page description, naming each gateway that has had a stable release. */
export function benchmarkPageDescription(report: BenchmarkReport): string {
  const list = new Intl.ListFormat("en", { type: "conjunction" }).format(
    releasedGatewayNames(report).names,
  );
  return `Daily GraphQL federation router (gateway) performance benchmarks: throughput, latency, memory and CPU for ${list}.`;
}

/** Returns the non-empty composition tables of a scenario, rows sorted by median throughput. */
export function scenarioGroups(
  scenario: BenchmarkScenario,
  variants: ReadonlyMap<string, BenchmarkCatalogEntry>,
): readonly ResultsGroup[] {
  const rows = scenarioRows(scenario).toSorted(
    (a, b) =>
      (b.status === "complete" ? b.throughput.medianRps : -1) -
        (a.status === "complete" ? a.throughput.medianRps : -1) ||
      a.variant.localeCompare(b.variant),
  );
  return COMPOSITION_GROUPS.flatMap((group) => {
    const groupRows = rows.filter(
      (row) => variants.get(row.variant)!.variant.composition === group.id,
    );
    if (groupRows.length === 0) {
      return [];
    }
    return {
      ...group,
      rows: groupRows,
      maxRps: Math.max(
        0,
        ...groupRows.map((row) =>
          isMeasured(row) ? row.throughput.medianRps : 0,
        ),
      ),
      winnerRps: Math.max(
        0,
        ...groupRows.map((row) =>
          isReliable(row) ? row.throughput.medianRps : -1,
        ),
      ),
    };
  });
}

/** Returns the accessible caption of a results table. */
export const tableCaption = (
  scenario: BenchmarkScenario,
  group: ResultsGroup,
  report: BenchmarkReport,
) =>
  `${SCENARIO_INFO[scenario.id].name} benchmark, ${group.name} composition, run ${report.run.number}. Median requests per second across measured runs, with 95th and 99.9th percentile latency, peak router memory in MiB, peak router memory per request in KiB, average router CPU utilization, the share of requests that succeeded, and run-to-run throughput variation.`;

/** Returns the peak memory in KiB divided by the median requests per second, or undefined without a memory measurement or throughput. */
export const memoryPerRequest = (row: BenchmarkMeasuredVariantResult) =>
  row.memory && row.throughput.medianRps > 0
    ? row.memory.peakRssKiB / row.throughput.medianRps
    : undefined;

/** Formats a request rate as a whole number. */
export const formatNumber = (value: number) =>
  new Intl.NumberFormat("en-US", { maximumFractionDigits: 0 }).format(value);

/** Formats KiB as whole MiB, without the unit. */
export const formatMemory = (kibibytes: number) =>
  new Intl.NumberFormat("en-US", { maximumFractionDigits: 0 }).format(
    kibibytes / 1024,
  );

/** Formats KiB with one decimal below 100 KiB, without the unit. */
export const formatKibibytes = (kibibytes: number) =>
  new Intl.NumberFormat("en-US", {
    minimumFractionDigits: kibibytes < 100 ? 1 : 0,
    maximumFractionDigits: kibibytes < 100 ? 1 : 0,
  }).format(kibibytes);

/** Formats milliseconds with one decimal below 100 ms, without the unit. */
export const formatLatency = (milliseconds: number) =>
  new Intl.NumberFormat("en-US", {
    minimumFractionDigits: milliseconds < 100 ? 1 : 0,
    maximumFractionDigits: milliseconds < 100 ? 1 : 0,
  }).format(milliseconds);

/** Formats the share of successful requests, rounded down so a failure never shows as 100%. */
export const formatReliability = (successful: number, total: number) => {
  if (total === 0) {
    return "—";
  }
  if (successful === total) {
    return "100%";
  }
  return `${(Math.floor((successful / total) * 10_000) / 100).toFixed(2)}%`;
};

/** Formats a date as day, month name and year in UTC. */
export const formatDate = (timestamp: string) =>
  new Intl.DateTimeFormat("en-GB", {
    day: "numeric",
    month: "long",
    year: "numeric",
    timeZone: "UTC",
  }).format(new Date(timestamp));

/** The run, hardware and link facts of a report. */
export interface BenchmarkFacts {
  readonly runNumber: number;
  /** The completion time, or the start time while the run is unfinished, or null. */
  readonly timestamp: string | null;
  readonly completed: boolean;
  /** The formatted `timestamp`, or undefined when it is null. */
  readonly date: string | undefined;
  /** The GitHub Actions run, or undefined when the report does not link one. */
  readonly runUrl: string | undefined;
  readonly sourceCommit: string;
  readonly hardware: readonly (readonly [label: string, value: string])[];
  readonly cpu: string;
  readonly cpuTopology: string;
  readonly memoryGb: number;
  readonly os: string;
  readonly subgraphs: string;
  /** The CPU cores the gateway is pinned to, taken from the first scenario that records them. */
  readonly gatewayCores: number | undefined;
  readonly warmupRuns: number | undefined;
  readonly measuredRuns: number | undefined;
  readonly links: {
    readonly repository: string;
    readonly query: string;
    readonly readme: string;
    readonly issues: string;
    readonly guild: string;
    readonly fusion: string;
  };
}

/** Collects the facts every design presents about a report. */
export function benchmarkFacts(report: BenchmarkReport): BenchmarkFacts {
  const { completedAt, startedAt } = report.run;
  const timestamp = completedAt ?? startedAt;
  const runId = benchmarkRunId(report);
  const source = `${BENCHMARK_REPOSITORY}/blob/${report.run.sourceCommit}`;
  const configs = report.scenarios.map((scenario) => scenario.config);
  const subgraphs = `${[report.subgraphs.framework.name, report.subgraphs.framework.version].filter(Boolean).join(" ")} (${formatPlatform(report.subgraphs.platform)})`;
  const cpuTopology =
    report.hardware.physicalCores === undefined
      ? `${report.hardware.hardwareThreads} hardware threads.`
      : `${report.hardware.physicalCores} physical cores (${report.hardware.hardwareThreads} hardware threads${(report.hardware.threadsPerCore ?? 1) > 1 ? ", SMT" : ""}).`;
  return {
    runNumber: report.run.number,
    timestamp,
    completed: completedAt !== undefined,
    date: timestamp === null ? undefined : formatDate(timestamp),
    runUrl: runId && `${BENCHMARK_REPOSITORY}/actions/runs/${runId}`,
    sourceCommit: report.run.sourceCommit,
    hardware: [
      ["Processor", report.hardware.cpuModel],
      ["CPU topology", cpuTopology],
      ["Memory", `${report.hardware.memoryGb} GB`],
      ["Operating system", report.hardware.os],
      ["Subgraphs", subgraphs],
    ],
    cpu: report.hardware.cpuModel,
    cpuTopology,
    memoryGb: report.hardware.memoryGb,
    os: report.hardware.os,
    subgraphs,
    gatewayCores: configs.find((config) => config.cpuAllocation?.gateway)
      ?.cpuAllocation?.gateway?.physicalCores,
    warmupRuns: configs[0]?.warmupRuns,
    measuredRuns: configs[0]?.measuredRuns,
    links: {
      repository: BENCHMARK_REPOSITORY,
      query: `${source}/k6/k6.js`,
      readme: `${source}/README.md`,
      issues: `${BENCHMARK_REPOSITORY}/issues`,
      guild: "https://github.com/graphql-hive/graphql-gateways-benchmark",
      fusion: BENCHMARK_FUSION_URL,
    },
  };
}

/** The process groups that logical CPUs are pinned to. */
export const CPU_GROUPS = [
  { id: "system", name: "OS & monitoring", color: "#9085e9" },
  { id: "k6", name: "Load generator", color: "#d95926" },
  { id: "gateway", name: "Router", color: "#3987e5" },
  { id: "subgraphs", name: "Subgraphs", color: "#199e70" },
] as const;
export type CpuGroupId = (typeof CPU_GROUPS)[number]["id"];

/** Returns hardware threads positioned by physical core, or undefined when topology or allocation is unavailable. */
export function cpuMap(report: BenchmarkReport) {
  const { physicalCores, coreThreads, threadsPerCore } = report.hardware;
  const allocation = report.scenarios.find(
    (scenario) => scenario.config.cpuAllocation,
  )?.config.cpuAllocation;
  if (
    !physicalCores ||
    !coreThreads ||
    !threadsPerCore ||
    !allocation ||
    coreThreads.length !== physicalCores ||
    coreThreads.some((core) => core.length !== threadsPerCore)
  ) {
    return undefined;
  }
  const cells = coreThreads.flatMap((threads, core) =>
    threads.map((thread, row) => ({
      thread,
      core,
      row,
      group: CPU_GROUPS.find(({ id }) =>
        allocation[id]?.threadIds.includes(thread),
      )?.id,
    })),
  );
  return cells.every((cell) => cell.group !== undefined) ? cells : undefined;
}

/** The fastest successful gateway variant and its nearest competing gateway, across both compositions. */
export interface ScenarioVerdict {
  readonly leader: BenchmarkCompletedVariantResult;
  /** The fastest successful variant of another gateway, or undefined when no other gateway succeeded. */
  readonly runnerUp: BenchmarkCompletedVariantResult | undefined;
  /** The leader's throughput advantage over the runner-up as a fraction, or 0 without a runner-up. */
  readonly lead: number;
  /** Whether the lead is smaller than the run variance of either result. */
  readonly tied: boolean;
}

/** Returns the verdict of a scenario, or undefined when no result is free of failed requests. */
export function scenarioVerdict(
  scenario: BenchmarkScenario,
  variants: ReadonlyMap<string, BenchmarkCatalogEntry>,
): ScenarioVerdict | undefined {
  const ranked = scenarioGroups(scenario, variants)
    .flatMap((group) => group.rows)
    .filter(isReliable)
    .toSorted((a, b) => b.throughput.medianRps - a.throughput.medianRps);
  const leader = ranked[0];
  if (!leader) {
    return undefined;
  }
  const gatewayId = variants.get(leader.variant)!.gateway.id;
  const runnerUp = ranked.find(
    (row) => variants.get(row.variant)!.gateway.id !== gatewayId,
  );
  const lead =
    runnerUp && runnerUp.throughput.medianRps > 0
      ? leader.throughput.medianRps / runnerUp.throughput.medianRps - 1
      : 0;
  const variance = Math.max(
    leader.throughput.cvPercent,
    runnerUp?.throughput.cvPercent ?? 0,
  );
  return {
    leader,
    runnerUp,
    lead,
    tied: runnerUp !== undefined && lead * 100 < variance,
  };
}

/** Returns a report that keeps only the results of one composition. */
export function compositionReport(
  report: BenchmarkReport,
  variants: ReadonlyMap<string, BenchmarkCatalogEntry>,
  composition: Composition,
): BenchmarkReport {
  return {
    ...report,
    scenarios: report.scenarios.map((scenario) => ({
      ...scenario,
      results: scenario.results.map((result) => ({
        ...result,
        variants: result.variants.filter(
          (row) =>
            variants.get(row.variant)!.variant.composition === composition,
        ),
      })),
    })),
  };
}
