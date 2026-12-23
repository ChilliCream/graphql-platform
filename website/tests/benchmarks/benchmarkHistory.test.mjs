import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { registerHooks } from "node:module";
import test from "node:test";
import {
  benchmarkVariants,
  parseBenchmarkHistory,
} from "../../src/helpers/benchmarkReport.ts";

const hooks = registerHooks({
  resolve(specifier, context, nextResolve) {
    return nextResolve(
      specifier === "@/src/helpers/benchmarkReport"
        ? new URL("../../src/helpers/benchmarkReport.ts", import.meta.url).href
        : specifier,
      context,
    );
  },
});
const {
  historySeries,
  historyTimeScale,
  historyDateIntervals,
  historyScale,
  latestCompletedPoint,
  seriesChange,
  subgraphChanges,
} = await import("../../src/components/benchmarks/benchmarkView.ts");
hooks.deregister();
const fixture = readFileSync(
  new URL("./fixtures/federation-benchmark-history.json", import.meta.url),
  "utf8",
);
const day = 86_400_000;

test("fits more run-date labels on wider charts at a consistent run interval", () => {
  const start = Date.parse("2026-07-22T12:00:00Z");
  const dates = [
    0, 1, 5, 8, 10, 14, 20, 29, 33, 36, 38, 40, 42, 49, 53, 57, 59, 61, 87,
  ].map((offset) => start + offset * day);
  const { intervals } = historyDateIntervals(dates);
  const ticks = (width) => {
    const { runs } = intervals.find(
      (interval) => interval.minWidth <= width && width < interval.maxWidth,
    );
    return dates.filter((_, index) => index % runs === 0);
  };
  const wide = ticks(1200);
  const narrow = ticks(260);
  assert.ok(wide.length >= 9);
  assert.ok(narrow.length < wide.length);
  for (const [ticks, width] of [
    [wide, 1200],
    [narrow, 260],
  ]) {
    assert.equal(ticks[0], dates[0]);
    assert.ok(ticks.every((tick) => dates.includes(tick)));
    const gaps = ticks
      .slice(1)
      .map((tick, index) => dates.indexOf(tick) - dates.indexOf(ticks[index]));
    assert.ok(Math.max(...gaps) === Math.min(...gaps));
    const bounds = ticks.map((tick, index) => {
      const x = (historyTimeScale(dates).x(tick) / 100) * width;
      return index === 0
        ? [0, 52]
        : tick === dates.at(-1)
          ? [width - 52, width]
          : [x - 26, x + 26];
    });
    assert.ok(
      bounds.slice(1).every(([left], index) => left - bounds[index][1] >= 16),
    );
  }
});

test("spaces recorded runs equally despite missing dates", () => {
  const start = Date.parse("2026-10-01T12:00:00Z");
  const scale = historyTimeScale([start, start + day, start + 4 * day]);
  assert.deepEqual(
    [scale.x(start), scale.x(start + day), scale.x(start + 4 * day)],
    [0, 50, 100],
  );
});
test("centers a single run without invalid coordinates", () => {
  const date = Date.parse("2026-10-01T12:00:00Z");
  const scale = historyTimeScale([date]);
  assert.deepEqual(
    { ticks: scale.ticks, position: scale.x(date) },
    { ticks: [date], position: 50 },
  );
});
test("sorts and deduplicates dates across series without adding missing dates", () => {
  const start = Date.parse("2026-07-22T12:00:00Z");
  const end = Date.parse("2026-10-17T12:00:00Z");
  const scale = historyTimeScale([end, start, start + day, end, start]);
  assert.deepEqual(scale.ticks, [start, start + day, end]);
  assert.deepEqual(scale.ticks.map(scale.x), [0, 50, 100]);
});
test("fits the value axis to the values with a margin and rounded ticks inside", () => {
  const { domain, ticks } = historyScale([200, 6200]);
  assert.deepEqual(domain, [0, 6500]);
  assert.deepEqual(ticks, [0, 2000, 4000, 6000]);
});
test("starts the value axis at 0 only when the values come close to 0", () => {
  const near = historyScale([1000, 5000]);
  const far = historyScale([3000, 5000]);
  assert.deepEqual(near.domain, [0, 5200]);
  assert.deepEqual(far.domain, [2900, 5100]);
  assert.deepEqual(far.ticks, [3000, 3500, 4000, 4500, 5000]);
});
test("centers values that barely vary in a domain a tenth of their highest value", () => {
  const { ticks, y } = historyScale([5000, 5100]);
  assert.equal(Math.round(y(5050)), 50);
  assert.deepEqual(ticks, [4800, 4900, 5000, 5100, 5200, 5300]);
});
test("positions a time between two charted runs in proportion to the time", () => {
  // arrange
  const start = Date.parse("2026-10-01T12:00:00Z");
  const scale = historyTimeScale([start, start + day, start + 5 * day]);

  // act
  const position = scale.x(start + 2 * day);

  // assert
  assert.equal(position, 62.5);
});
test("retains repeated versions and all runs sorted by completion time", () => {
  const history = parseBenchmarkHistory(fixture);
  const scenario = structuredClone(history.scenarios[0]);
  const variant = scenario.variants[0];
  const base = variant.results[0];
  variant.results = Array.from({ length: 5 }, (_, index) => ({
    ...base,
    run: {
      number: index + 1,
      startedAt: "2026-09-01T00:00:00Z",
      completedAt: `2026-10-0${5 - index}T12:00:00Z`,
    },
  }));
  const series = historySeries(scenario, benchmarkVariants(history))[0];
  assert.deepEqual(
    series.points.map((point) => [point.runNumber, point.version]),
    [5, 4, 3, 2, 1].map((number) => [number, base.version]),
  );
});
test("allows empty result lists and start-time fallback", () => {
  const history = JSON.parse(fixture);
  history.scenarios[0].variants[0].results = [];
  const result = history.scenarios[0].variants[1].results[0];
  result.run.startedAt = result.run.completedAt;
  result.run.completedAt = null;
  const parsed = parseBenchmarkHistory(JSON.stringify(history));
  const series = historySeries(parsed.scenarios[0], benchmarkVariants(parsed));
  assert.equal(series[0].points[0].timestamp, Date.parse(result.run.startedAt));
});
test("preserves each history point's planned repetition count", () => {
  // arrange
  const history = parseBenchmarkHistory(fixture);
  const scenario = history.scenarios[0];
  const results = scenario.variants[0].results;
  results[0].measuredRuns = 9;
  results[1].measuredRuns = 5;

  // act
  const series = historySeries(scenario, benchmarkVariants(history));

  // assert
  assert.deepEqual(
    series[0].points.map((point) => point.measuredRuns),
    [9, 5, undefined],
  );
});
test("rejects malformed dates and missing subgraph metadata", () => {
  for (const mutate of [
    (result) => {
      result.run.completedAt = "2026-02-30T12:00:00Z";
    },
    (result) => {
      delete result.subgraphs;
    },
  ]) {
    const history = JSON.parse(fixture);
    mutate(history.scenarios[0].variants[0].results[0]);
    assert.throws(() => parseBenchmarkHistory(JSON.stringify(history)));
  }
});

test("includes years when requested for a cross-year axis", async () => {
  const { formatHistoryDate } =
    await import("../../src/components/benchmarks/benchmarkView.ts");
  assert.deepEqual(
    [
      formatHistoryDate(Date.parse("2025-12-31T12:00:00Z"), true),
      formatHistoryDate(Date.parse("2026-01-01T12:00:00Z"), true),
    ],
    ["31 Dec 2025", "1 Jan 2026"],
  );
});

test("distributes 40 six-month samples evenly without a short final interval", () => {
  // arrange
  const history = parseBenchmarkHistory(fixture);
  const scenario = structuredClone(history.scenarios[0]);
  const variant = scenario.variants[0];
  scenario.variants = [variant];
  const base = variant.results[0];
  const start = Date.parse("2026-04-17T12:00:00Z");
  variant.results = Array.from({ length: 184 }, (_, index) => ({
    ...base,
    run: {
      number: 1000 + index,
      completedAt: new Date(start + index * day).toISOString(),
    },
  }));
  // act
  const points = historySeries(scenario, benchmarkVariants(history))[0].points;
  const gaps = points
    .slice(1)
    .map((point, index) => (point.timestamp - points[index].timestamp) / day);
  // assert
  assert.deepEqual(
    [points[0].runNumber, points.at(-1).runNumber, points.length],
    [1000, 1183, 40],
  );
  assert.ok(gaps.every((gap) => gap === 4 || gap === 5));
});
test("keeps failed runs that fall between samples", () => {
  // arrange
  const history = parseBenchmarkHistory(fixture);
  const scenario = structuredClone(history.scenarios[0]);
  const variant = scenario.variants[0];
  scenario.variants = [variant];
  const base = variant.results[0];
  const start = Date.parse("2026-04-17T12:00:00Z");
  variant.results = Array.from({ length: 184 }, (_, index) => ({
    ...base,
    ...(index === 2 ? { status: "failed" } : {}),
    run: {
      number: 1000 + index,
      completedAt: new Date(start + index * day).toISOString(),
    },
  }));
  // act
  const points = historySeries(scenario, benchmarkVariants(history))[0].points;

  // assert
  assert.deepEqual(
    [
      points.filter((point) => point.failed).map((point) => point.runNumber),
      points.length,
    ],
    [[1002], 41],
  );
});
test("excludes failed runs from the change and latest completed point", () => {
  const history = parseBenchmarkHistory(fixture);
  const scenario = structuredClone(history.scenarios[0]);
  const variant = scenario.variants[0];
  const base = variant.results[0];
  variant.results = [100, 110, 50].map((rps, index) => ({
    ...base,
    ...(index === 2 ? { status: "failed" } : {}),
    version: `1.${index}.0`,
    run: { number: index + 1, completedAt: `2026-10-0${index + 1}T12:00:00Z` },
    throughput: { ...base.throughput, medianRps: rps },
  }));
  const series = historySeries(scenario, benchmarkVariants(history))[0];
  assert.deepEqual(
    [seriesChange(series, "rps"), latestCompletedPoint(series).runNumber],
    [{ value: (110 - 100) / 100, from: "1.0.0", to: "1.1.0" }, 2],
  );
});
test("plots the peak memory in MiB and the average CPU of each run", () => {
  // arrange
  const history = parseBenchmarkHistory(fixture);
  const scenario = structuredClone(history.scenarios[0]);
  const variant = scenario.variants[0];
  const base = variant.results[0];
  variant.results = [
    {
      ...base,
      memory: { peakRssKiB: 2_206_428 },
      cpu: { ...base.cpu, avgUtilizationPercent: 73.6 },
    },
    { ...base, memory: undefined, cpu: undefined },
  ].map((result, index) => ({
    ...result,
    run: { number: index + 1, completedAt: `2026-10-0${index + 1}T12:00:00Z` },
  }));

  // act
  const series = historySeries(scenario, benchmarkVariants(history))[0];

  // assert
  assert.deepEqual(
    series.points.map((point) => [point.memory, point.cpu]),
    [
      [2154.7, 73.6],
      [undefined, undefined],
    ],
  );
});
test("computes a metric change from the completed runs that recorded the metric", () => {
  // arrange
  const history = parseBenchmarkHistory(fixture);
  const scenario = structuredClone(history.scenarios[0]);
  const variant = scenario.variants[0];
  const base = variant.results[0];
  variant.results = [102_400, undefined, 153_600, 51_200].map(
    (peakRssKiB, index) => ({
      ...base,
      ...(index === 3 ? { status: "failed" } : {}),
      version: `1.${index}.0`,
      run: {
        number: index + 1,
        completedAt: `2026-10-0${index + 1}T12:00:00Z`,
      },
      memory: peakRssKiB === undefined ? undefined : { peakRssKiB },
    }),
  );

  // act
  const series = historySeries(scenario, benchmarkVariants(history))[0];

  // assert
  assert.deepEqual(seriesChange(series, "memory"), {
    value: (150 - 100) / 100,
    from: "1.0.0",
    to: "1.2.0",
  });
});
test("accepts failed history results with fewer runs than configured", () => {
  const history = JSON.parse(fixture);
  const result = history.scenarios[0].variants[0].results[0];
  result.status = "failed";
  result.throughput.runsRps = [
    result.throughput.worstRps,
    result.throughput.bestRps,
  ];
  const parsed = parseBenchmarkHistory(JSON.stringify(history));
  assert.equal(parsed.scenarios[0].variants[0].results[0].status, "failed");
});
test("rejects unknown history result statuses", () => {
  const history = JSON.parse(fixture);
  history.scenarios[0].variants[0].results[0].status = "complete";
  assert.throws(
    () => parseBenchmarkHistory(JSON.stringify(history)),
    /Unknown benchmark report value/,
  );
});
test("labels each run with the platform features it ran with", () => {
  const platform = (version, features) => ({
    language: { name: "C#" },
    runtime: { name: ".NET", version },
    features,
  });
  const aot = [{ id: "aot", name: "AOT" }];
  const entry = (id, features) => ({
    gateway: { id: "fusion", name: "Fusion" },
    variant: {
      id,
      version: "16.7.0",
      composition: "composite-schema",
      platform: platform("11.0.0", features),
    },
  });
  const variants = new Map([
    ["fusion-aot-11", entry("fusion-aot-11", aot)],
    ["fusion-net-11", entry("fusion-net-11", [])],
  ]);
  const result = (number, runtime, features) => ({
    version: "16.7.0",
    run: {
      number,
      startedAt: `2026-10-0${number}T00:00:00Z`,
      completedAt: `2026-10-0${number}T12:00:00Z`,
    },
    platform: platform(runtime, features),
    throughput: { medianRps: 1000, runsRps: [1000] },
  });
  const [series] = historySeries(
    {
      variants: [
        {
          variant: "fusion-aot-11",
          results: [result(1, "10.0.13", []), result(2, "11.0.0", aot)],
        },
      ],
    },
    variants,
  );
  assert.deepEqual(
    series.points.map((point) => point.runtime),
    [".NET 10", ".NET 11 AOT"],
  );
});
test("samples the same run dates for every series", () => {
  const history = parseBenchmarkHistory(fixture);
  const scenario = structuredClone(history.scenarios[0]);
  const [long, short] = scenario.variants;
  const base = long.results[0];
  const start = Date.parse("2026-07-01T12:00:00Z");
  const runs = (from, to) =>
    Array.from({ length: to - from + 1 }, (_, offset) => ({
      ...base,
      run: {
        number: from + offset,
        completedAt: new Date(start + (from + offset) * day).toISOString(),
      },
    }));
  long.results = runs(0, 41);
  short.results = runs(39, 41);
  scenario.variants = [long, short];
  const [longSeries, shortSeries] = historySeries(
    scenario,
    benchmarkVariants(history),
  );
  const longRuns = new Set(longSeries.points.map((point) => point.runNumber));
  assert.deepEqual(
    shortSeries.points.map((point) => [
      point.runNumber,
      longRuns.has(point.runNumber),
    ]),
    [
      [39, true],
      [40, true],
      [41, true],
    ],
  );
});
test("names a preview by its major version without renaming the released series", () => {
  const platform = { language: { name: "Rust" } };
  const entry = (id, version, preview) => ({
    gateway: { id: "apollo-router", name: "Apollo Router" },
    variant: {
      id,
      version,
      ...(preview ? { preview: true } : {}),
      composition: "apollo-federation",
      platform,
    },
  });
  const variants = new Map([
    ["apollo-router", entry("apollo-router", "2.18.0", false)],
    ["apollo-router-v3", entry("apollo-router-v3", "3.0.0-preview.0", true)],
  ]);
  const result = (version) => ({
    version,
    run: { number: 1, completedAt: "2026-10-01T12:00:00Z" },
    platform,
    throughput: { medianRps: 1000, runsRps: [1000] },
  });
  const series = historySeries(
    {
      variants: [
        { variant: "apollo-router", results: [result("2.18.0")] },
        { variant: "apollo-router-v3", results: [result("3.0.0-preview.0")] },
      ],
    },
    variants,
  );
  assert.deepEqual(
    series.map((item) => item.name),
    ["Apollo Router", "Apollo Router 3.x"],
  );
});

const subgraphRun = (offset, framework, runtime) => ({
  run: {
    number: offset,
    completedAt: new Date(
      Date.parse("2026-10-01T12:00:00Z") + offset * day,
    ).toISOString(),
  },
  subgraphs: {
    framework,
    platform: {
      language: { name: "C#" },
      runtime: { name: ".NET", version: runtime },
    },
  },
});
const hotChocolate = (version) => ({ name: "Hot Chocolate", version });

test("marks a subgraph change only when the framework or runtime moves to another minor or major version", () => {
  // arrange
  const scenario = {
    variants: [
      {
        results: [
          subgraphRun(0, hotChocolate("16.6.8"), "10.0.13"),
          subgraphRun(2, hotChocolate("16.7.0"), "10.0.14"),
          subgraphRun(4, hotChocolate("16.7.0"), "11.0.0"),
        ],
      },
      {
        results: [
          subgraphRun(1, hotChocolate("16.6.9"), "10.0.13"),
          subgraphRun(3, hotChocolate("16.7.1"), "10.0.15"),
        ],
      },
    ],
  };

  // act
  const changes = subgraphChanges(scenario);

  // assert
  assert.deepEqual(changes, [
    {
      timestamp: Date.parse("2026-10-03T12:00:00Z"),
      components: [{ from: "Hot Chocolate 16.6.9", to: "16.7.0" }],
    },
    {
      timestamp: Date.parse("2026-10-05T12:00:00Z"),
      components: [{ from: ".NET 10.0.15", to: "11.0.0" }],
    },
  ]);
});
test("names the framework on both sides of a subgraph change that replaces it", () => {
  // arrange
  const scenario = {
    variants: [
      {
        results: [
          subgraphRun(0, hotChocolate("16.7.0"), "10.0.15"),
          subgraphRun(1, { name: "Other", version: "16.7.0" }, "10.0.15"),
        ],
      },
    ],
  };

  // act
  const changes = subgraphChanges(scenario);

  // assert
  assert.deepEqual(changes, [
    {
      timestamp: Date.parse("2026-10-02T12:00:00Z"),
      components: [{ from: "Hot Chocolate 16.7.0", to: "Other 16.7.0" }],
    },
  ]);
});
