import { motion } from "motion/react";
import type { Ref } from "react";

import { FOCUS_RING } from "@/src/components/focusRing";
import { useReducedMotionPreference } from "@/src/nitro/lib/motion";

import { Words } from "./Bubble";
import { PopArrow } from "./PopArrow";

interface PopBubbleProps {
  readonly ref: Ref<HTMLButtonElement>;
  readonly popped: boolean;
  readonly onToggle: () => void;
}

/**
 * Lies over the bubble of `Projects.CanWrite` and pops it. Afterwards it is an empty
 * bubble that brings the step back. The scene moves and sizes it.
 */
export function PopBubble({ ref, popped, onToggle }: PopBubbleProps) {
  const reducedMotion = useReducedMotionPreference();
  return (
    <button
      ref={ref}
      type="button"
      onClick={onToggle}
      className={`group pointer-events-auto invisible absolute top-0 left-0 cursor-pointer rounded-full ${FOCUS_RING}`}
    >
      {popped ? (
        <motion.span
          key="popped"
          initial={{ opacity: 0 }}
          animate={{ opacity: 1 }}
          transition={{ delay: 0.35, duration: 0.3 }}
          className="border-cc-ink-dim bg-cc-bg/80 group-hover:border-cc-heading absolute inset-0 flex flex-col items-center justify-center rounded-full border border-dashed transition-colors"
        >
          <span className="text-cc-heading font-mono text-[0.7rem] font-semibold sm:text-sm">
            <Words text="Projects.CanWrite" />
          </span>
          <span className="text-cc-prose mt-0.5 text-[0.7rem] leading-tight sm:text-[0.8rem]">
            put it back
          </span>
        </motion.span>
      ) : (
        <>
          <span className="bg-cc-heading/0 group-hover:bg-cc-heading/8 absolute inset-[4%] rounded-full transition-colors" />
          {!reducedMotion && (
            <motion.span
              className="border-cc-heading absolute inset-0 rounded-full border-2"
              initial={{ opacity: 0, scale: 0.94 }}
              animate={{ opacity: [0, 0.7, 0], scale: [0.94, 1, 1.16] }}
              transition={{ duration: 1.5, repeat: Infinity, repeatDelay: 1.6 }}
            />
          )}
          <span className="absolute bottom-full left-1/2 flex -translate-x-[72%] items-end pb-0.5 whitespace-nowrap sm:pb-1">
            <span className="font-heading text-cc-heading bg-cc-bg/75 mb-5 -rotate-4 rounded-full px-3 pt-1.5 pb-0.5 text-base transition-transform group-hover:-translate-y-0.5 sm:mb-7 sm:text-xl">
              Pop this bubble
            </span>
            <PopArrow className="text-cc-heading h-8 w-7 sm:h-11 sm:w-10" />
            <span className="sr-only">
              {" "}
              to delete the Projects.CanWrite check
            </span>
          </span>
        </>
      )}
    </button>
  );
}
