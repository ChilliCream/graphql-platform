import type { ReactNode } from "react";

interface LegendProps {
  readonly children: ReactNode;
}

export function Legend({ children }: LegendProps) {
  return (
    <div className="text-cc-ink-dim mt-5 flex flex-wrap items-center justify-center gap-x-5 gap-y-2 text-xs">
      {children}
    </div>
  );
}
