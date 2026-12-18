interface UsageBarProps {
  readonly label: string;
  readonly value: string;
  readonly percent: number;
  readonly critical?: boolean;
}

/** A labeled utilization bar. */
export function UsageBar({
  label,
  value,
  percent,
  critical = false,
}: UsageBarProps) {
  return (
    <div>
      <div className="mb-1.5 flex items-baseline justify-between gap-3 text-sm">
        <span className="text-cc-prose font-medium">{label}</span>
        <span
          className={`font-mono font-bold tabular-nums ${
            critical ? "text-cc-danger" : "text-cc-heading"
          }`}
        >
          {value}
        </span>
      </div>
      <div className="border-cc-card-border/70 bg-cc-surface/80 h-4 overflow-hidden rounded-md border">
        <div
          style={{ width: `${percent}%` }}
          className={`h-full ${critical ? "bg-cc-danger" : "bg-cc-success"}`}
        />
      </div>
    </div>
  );
}
