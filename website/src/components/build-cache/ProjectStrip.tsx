interface ProjectStripProps {
  readonly projectCount: number;
  /** Index of the project whose source changed. */
  readonly changedIndex: number;
}

/**
 * One square per project of a solution: the changed one, and the ones that are
 * recompiled without a source change.
 */
export function ProjectStrip({
  projectCount,
  changedIndex,
}: ProjectStripProps) {
  return (
    <div className="flex min-w-0 grow gap-0.5">
      {Array.from({ length: projectCount }, (_, index) => (
        <span
          key={index}
          className={`h-4 min-w-0 grow rounded-[2px] ${
            index === changedIndex ? "bg-cc-amber" : "bg-cc-danger"
          }`}
        />
      ))}
    </div>
  );
}
