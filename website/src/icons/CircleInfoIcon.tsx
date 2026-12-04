interface CircleInfoIconProps {
  readonly className?: string;
}

export function CircleInfoIcon({ className }: CircleInfoIconProps) {
  return (
    <svg
      aria-hidden="true"
      className={className}
      width="14"
      height="14"
      viewBox="0 0 24 24"
    >
      <circle cx="12" cy="12" r="10" fill="currentColor" />
      <path
        d="M12 11v5.5"
        fill="none"
        stroke="var(--color-cc-bg)"
        strokeWidth="2"
        strokeLinecap="round"
      />
      <circle cx="12" cy="7.5" r="1.1" fill="var(--color-cc-bg)" />
    </svg>
  );
}
