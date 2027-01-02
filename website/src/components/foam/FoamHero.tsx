"use client";

import { type PointerEvent, useEffect, useRef, useState } from "react";

import { ButtonRow } from "@/src/components/ButtonRow";
import { useElementRegistry } from "@/src/components/mocha/useElementRegistry";
import { OutlineButton, SolidButton } from "@/src/design-system/Button";

import { Words } from "./Bubble";
import { Comparison } from "./Comparison";
import { HeroScene, type StepId } from "./HeroScene";
import { BAD, FILM_GRADIENT, OK } from "./palette";
import { PopBubble } from "./PopBubble";
import type { ProofVariant } from "./proof";
import { useFoamCanvas } from "./useFoamCanvas";

const STEPS: readonly {
  readonly id: StepId;
  readonly name: string;
  readonly role: string;
}[] = [
  { id: "get", name: "Projects.GetById", role: "loads the project" },
  { id: "check", name: "Projects.CanWrite", role: "checks write access" },
  { id: "copy", name: "copy", role: "is an unchecked copy" },
  {
    id: "rename",
    name: "Projects.Write.Rename",
    role: "needs a checked project",
  },
];

/**
 * The Foam hero: a foam in which each step of `RenameProject` is a bubble, above
 * the handler it replaces. Popping the bubble of the check deletes it from the code,
 * and the wall in front of `Projects.Write.Rename` shows whether its requirement is met.
 */
export function FoamHero() {
  const [variant, setVariant] = useState<ProofVariant>("written");
  const rootRef = useRef<HTMLElement>(null);
  const slotRef = useRef<HTMLDivElement>(null);
  const canvasRef = useRef<HTMLCanvasElement>(null);
  const backdropRef = useRef<HTMLCanvasElement>(null);
  const { els: labels, set: label } = useElementRegistry<HTMLElement>();
  const sceneRef = useRef<HeroScene>(null);

  useEffect(() => {
    sceneRef.current = new HeroScene({
      slot: () => {
        const root = rootRef.current?.getBoundingClientRect();
        const slot = slotRef.current?.getBoundingClientRect();
        return {
          x: (slot?.left ?? 0) - (root?.left ?? 0),
          y: (slot?.top ?? 0) - (root?.top ?? 0),
          width: slot?.width ?? 0,
          height: slot?.height ?? 0,
        };
      },
      label: (id) => labels.get(id) ?? null,
      backdrop: () => backdropRef.current,
    });
  }, [labels]);

  const draw = useFoamCanvas(canvasRef, sceneRef);

  useEffect(() => {
    sceneRef.current?.setVariant(variant);
    draw();
  }, [variant, draw]);

  const movePointer = (event: PointerEvent<HTMLElement>) => {
    const root = event.currentTarget.getBoundingClientRect();
    sceneRef.current?.setPointer({
      x: event.clientX - root.left,
      y: event.clientY - root.top,
    });
  };

  const holds = variant === "written";

  return (
    <section
      ref={rootRef}
      onPointerMove={movePointer}
      onPointerLeave={() => sceneRef.current?.setPointer(null)}
      className="relative overflow-hidden"
    >
      <div aria-hidden="true" className="pointer-events-none absolute inset-0">
        <canvas ref={backdropRef} className="absolute inset-0 h-full w-full" />
        <canvas ref={canvasRef} className="absolute inset-x-0 top-0 w-full" />
        <div className="to-cc-bg absolute inset-x-0 bottom-0 h-64 bg-linear-to-b from-transparent" />
      </div>

      {/* Before the content, so the bubble comes first with the keyboard too. */}
      <div className="pointer-events-none absolute inset-0 z-10">
        <PopBubble
          ref={label("pop")}
          popped={!holds}
          onToggle={() => setVariant(holds ? "removed" : "written")}
        />
        {STEPS.map(({ id, name, role }) => (
          <div
            key={id}
            ref={label(id)}
            className="invisible absolute top-0 left-0 w-max max-w-28 text-center opacity-0"
          >
            <span className="text-cc-heading block font-mono text-[0.7rem] font-semibold sm:text-sm">
              <Words text={name} />
            </span>
            <span className="text-cc-prose mt-1 block text-[0.8rem] leading-tight text-balance max-sm:hidden">
              {role}
            </span>
          </div>
        ))}
        <span
          ref={label("contract")}
          className="bg-cc-bg/85 absolute top-0 left-0 translate-y-1 rounded-full border px-2.5 py-1 text-[0.7rem] font-semibold whitespace-nowrap opacity-0 sm:translate-y-5 sm:text-xs"
          style={{
            color: holds ? OK : BAD,
            borderColor: holds ? `${OK}66` : `${BAD}88`,
          }}
        >
          {holds ? "checked" : "not checked, build fails"}
        </span>
      </div>

      <div className="relative mx-auto max-w-6xl px-5 pt-26 pb-14 sm:px-12 sm:pb-22">
        <div className="pt-12 lg:flex lg:min-h-[28.5rem] lg:items-center lg:pt-0">
          <div className="relative z-10 max-w-xl lg:w-[52%]">
            <h1 className="font-heading text-cc-heading sm:text-h2 xl:text-h1 text-[2.5rem] leading-[1.15] xl:whitespace-nowrap">
              Small steps.
              <br />
              <span
                className="bg-clip-text text-transparent"
                style={{ backgroundImage: FILM_GRADIENT }}
              >
                Big guarantees.
              </span>
            </h1>
            <p className="font-heading text-cc-heading text-h6 sm:text-h5 mt-5">
              Proven paths. Fewer surprises.
            </p>
            <p className="text-cc-ink mt-4 max-w-md text-base sm:text-lg">
              Foam is a .NET library for building handlers from small steps.
              Leave out a required check, and the compiler shows you where it’s
              missing.
            </p>
            <ButtonRow align="start" className="mt-7">
              <SolidButton href="/docs/foam/first-step">
                Write your first step
              </SolidButton>
              <OutlineButton href="#errors">Watch it run</OutlineButton>
            </ButtonRow>
          </div>
        </div>

        <div
          ref={slotRef}
          aria-hidden="true"
          className="pointer-events-none h-[17rem] sm:h-96 lg:absolute lg:top-26 lg:left-[52%] lg:h-[28.5rem] lg:w-[min(50vw,42rem)]"
        />

        <Comparison variant={variant} />
      </div>
    </section>
  );
}
