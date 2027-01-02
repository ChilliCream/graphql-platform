import type { CSSProperties } from "react";

interface FoamProps {
  readonly className?: string;
  readonly style?: CSSProperties;
}

/**
 * Intrinsic size of the artwork in sheet units, the size of the other cups, so
 * a single scale factor sizes the whole set relative to each other (see
 * {@link "@/src/icons/productArtwork"}).
 */
export const FOAM_ARTWORK = { width: 59, height: 84 };

/**
 * Foam product drink, inlined as SVG so it ships in the HTML and can be sized
 * and positioned with CSS. Decorative by default.
 */
export function Foam({ className, style }: FoamProps) {
  return (
    <svg
      viewBox="0 0 59 84"
      aria-hidden="true"
      className={className}
      style={style}
    >
      <path
        d="M6 27H53L47.6 80a4 4 0 0 1-4 3.600H15.400a4 4 0 0 1-4-3.600Z"
        fill="#f5f0ea"
      />
      <path
        d="M10.100 31H48.900L44.300 77.200a2 2 0 0 1-2 1.800H16.700a2 2 0 0 1-2-1.800Z"
        fill="#5f86d8"
      />
      <path
        d="M10.100 31H48.900L48.300 37H10.700Z"
        fill="#0e1522"
        opacity=".3"
      />
      <g fill="#f5f0ea">
        <rect x="2.500" y="20" width="54" height="13" rx="6.500" />
        <circle cx="12" cy="20" r="8" />
        <circle cx="25" cy="14.500" r="10.500" />
        <circle cx="38.500" cy="17" r="9" />
        <circle cx="48.500" cy="21" r="6.500" />
        <circle cx="42.500" cy="4" r="3" />
      </g>
      <g fill="#0e1522" opacity=".1">
        <circle cx="12" cy="21" r="3" />
        <circle cx="22" cy="12" r="4" />
        <circle cx="19" cy="24.500" r="2" />
        <path d="M29.500 5.100a10.500 10.500 0 0 1 5.100 5.200 9 9 0 0 1 12.800 4.500 6.500 6.500 0 0 1 7.500 7.100 6.500 6.500 0 0 1-2.200 10.900L47.600 80a4 4 0 0 1-4 3.600H29.500Z" />
      </g>
    </svg>
  );
}
