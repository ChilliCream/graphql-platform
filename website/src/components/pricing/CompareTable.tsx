import { FeatureComparison } from "@/src/components/FeatureComparison";
import { TIERS } from "@/src/components/pricing/pricingData";
import strings from "./CompareTable.strings";

/** Shorthand for a row where every tier includes the capability. */
function all(label: string) {
  return { label, free: true, payg: true, dedicated: true, self: true };
}

const {
  plans,
  gateway,
  lifecycle,
  observability,
  delivery,
  security,
  developer,
  support,
} = strings;

// The groups, the rows, their order and which tier includes what are data,
// and so is a cell that is a number with its unit alone. The labels and every
// cell with a word in it come from the string set.
const COMPARISON = [
  {
    title: plans.title,
    rows: [
      {
        label: plans.monthlyPrice.label,
        free: "$0",
        payg: plans.monthlyPrice.payg,
        dedicated: plans.monthlyPrice.dedicated,
        self: plans.monthlyPrice.self,
      },
      {
        label: plans.deploymentModel.label,
        free: plans.deploymentModel.shared,
        payg: plans.deploymentModel.shared,
        dedicated: plans.deploymentModel.dedicated,
        self: plans.deploymentModel.self,
      },
      {
        label: plans.operations.label,
        free: "1M",
        payg: plans.operations.payg,
        dedicated: plans.operations.dedicated,
        self: plans.operations.self,
      },
      {
        label: plans.ingest.label,
        free: "2 GB",
        payg: plans.ingest.payg,
        dedicated: plans.ingest.dedicated,
        self: plans.ingest.self,
      },
      {
        label: plans.retention.label,
        free: plans.retention.free,
        payg: plans.retention.payg,
        dedicated: plans.retention.configurable,
        self: plans.retention.configurable,
      },
      {
        label: plans.pricingModel.label,
        free: plans.pricingModel.free,
        payg: plans.pricingModel.payg,
        dedicated: plans.pricingModel.dedicated,
        self: plans.pricingModel.self,
      },
    ],
  },
  {
    title: gateway.title,
    rows: [
      all(gateway.oauth),
      all(gateway.authorization),
      all(gateway.rateLimiting),
      all(gateway.caching),
      all(gateway.subscriptions),
      all(gateway.federation),
      all(gateway.middleware),
    ],
  },
  {
    title: lifecycle.title,
    rows: [
      all(lifecycle.schemaRegistry),
      all(lifecycle.clientRegistry),
      all(lifecycle.classification),
      all(lifecycle.checks),
      all(lifecycle.promotion),
      all(lifecycle.orchestration),
      all(lifecycle.aspire),
    ],
  },
  {
    title: observability.title,
    rows: [
      all(observability.telemetry),
      all(observability.operations),
      all(observability.clients),
      all(observability.resolvers),
      all(observability.tracing),
      all(observability.monitoring),
      all(observability.reporting),
    ],
  },
  {
    title: delivery.title,
    rows: [
      all(delivery.persistedOperations),
      all(delivery.costAnalysis),
      all(delivery.requestLimits),
      all(delivery.auditLog),
      all(delivery.rollback),
      all(delivery.distributionCache),
    ],
  },
  {
    title: security.title,
    rows: [
      {
        label: security.roles,
        free: false,
        payg: false,
        dedicated: true,
        self: true,
      },
      {
        label: security.sso,
        free: false,
        payg: false,
        dedicated: true,
        self: true,
      },
      {
        label: security.auditLog,
        free: false,
        payg: false,
        dedicated: true,
        self: true,
      },
      all(security.apiKeys),
    ],
  },
  {
    title: developer.title,
    rows: [
      {
        label: developer.ide.label,
        free: developer.ide.endpoint,
        payg: developer.ide.endpoint,
        dedicated: developer.ide.endpoint,
        self: developer.ide.endpoint,
      },
      all(developer.mcp),
      all(developer.openApi),
    ],
  },
  {
    title: support.title,
    rows: [
      {
        label: support.channel.label,
        free: support.channel.free,
        payg: support.channel.payg,
        dedicated: support.channel.dedicated,
        self: support.channel.self,
      },
      {
        label: support.releases.label,
        free: support.releases.continuous,
        payg: support.releases.continuous,
        dedicated: support.releases.continuous,
        self: support.releases.self,
      },
      {
        label: support.onboarding.label,
        free: support.onboarding.community,
        payg: support.onboarding.community,
        dedicated: support.onboarding.dedicated,
        self: support.onboarding.self,
      },
    ],
  },
];

/**
 * The pricing feature comparison: maps the tier-keyed comparison data onto the
 * shared `FeatureComparison` table.
 */
export function CompareTable() {
  const columns = TIERS.map((tier) => tier.name);
  const groups = COMPARISON.map((group) => ({
    title: group.title,
    rows: group.rows.map((row) => ({
      label: row.label,
      cells: TIERS.map((tier) => row[tier.id]),
    })),
  }));

  return (
    <FeatureComparison
      id="compare"
      className="mt-24 scroll-mt-24 sm:mt-28"
      eyebrow={strings.eyebrow}
      heading={strings.heading}
      columns={columns}
      groups={groups}
    />
  );
}
