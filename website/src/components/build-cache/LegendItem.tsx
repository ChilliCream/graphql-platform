interface LegendItemProps {
  readonly swatchClassName: string;
  readonly label: string;
}

export function LegendItem({ swatchClassName, label }: LegendItemProps) {
  return (
    <span className="flex items-center gap-1.5">
      <span
        className={`inline-block h-2.5 w-2.5 shrink-0 rounded-xs ${swatchClassName}`}
      />
      <span>{label}</span>
    </span>
  );
}
