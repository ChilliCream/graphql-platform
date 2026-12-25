import type { ReactNode } from "react";

import { ArrowLink } from "@/src/components/ArrowLink";
import { ButtonRow } from "@/src/components/ButtonRow";
import { CSharpSnippet } from "@/src/components/CSharpSnippet";
import { DrinkIcon } from "@/src/components/home/DrinkIcon";
import { OutlineButton, SolidButton } from "@/src/design-system/Button";
import { Foam } from "@/src/icons/Foam";
import { Mocha } from "@/src/icons/Mocha";

import { AgentMessage } from "./AgentMessage";
import { BubbleArt } from "./Bubble";
import { Contract } from "./Contract";
import { Explorer } from "./Explorer";
import { PathProof } from "./PathProof";
import { PlanExplorer } from "./PlanExplorer";
import { Reuse } from "./Reuse";
import { Simulation } from "./Simulation";
import {
  EXECUTOR_HOST,
  HOT_CHOCOLATE_HOST,
  MINIMAL_API_HOST,
  MOCHA_HOST,
} from "./snippets";
import { SoonTag } from "./SoonTag";
import { StepAnatomy } from "./StepAnatomy";

interface SectionProps {
  /** Target of links to the section. */
  readonly id?: string;
  readonly children: ReactNode;
}

function Section({ id, children }: SectionProps) {
  return (
    <section
      id={id}
      className="border-cc-card-border scroll-mt-12 border-t sm:scroll-mt-4"
    >
      <div className="mx-auto max-w-6xl px-5 py-14 sm:px-12 sm:py-22">
        {children}
      </div>
    </section>
  );
}

interface IntroProps {
  readonly title: ReactNode;
  readonly centered?: boolean;
  readonly children: ReactNode;
}

function Intro({ title, centered = false, children }: IntroProps) {
  return (
    <div
      className={`mb-10 max-w-2xl sm:mb-12 ${centered ? "mx-auto text-center" : ""}`}
    >
      <h2 className="font-heading text-cc-heading text-h4 sm:text-h3 text-balance">
        {title}
      </h2>
      <p className="text-cc-ink mt-5 text-base text-pretty sm:text-lg">
        {children}
      </p>
    </div>
  );
}

interface LessonProps {
  readonly title: string;
  readonly text: string;
  /** The card the text is about. */
  readonly children: ReactNode;
}

function Lesson({ title, text, children }: LessonProps) {
  return (
    <div>
      <h3 className="font-heading text-cc-heading text-h5 text-balance">
        {title}
      </h3>
      <p className="text-cc-ink text-body mt-3 mb-6 max-w-2xl text-pretty">
        {text}
      </p>
      {children}
    </div>
  );
}

export function StepsSection() {
  return (
    <Section>
      <Intro title="Break your handler into steps.">
        A step does one job. This one takes an ID and returns the project, or an
        error that says which ID is missing.
      </Intro>
      <StepAnatomy />
      <div className="mt-14">
        <Lesson
          title="Reuse the first two steps"
          text="To archive a project, keep the lookup and the permission check. Only the last step changes. Try both LINQ and method calls below."
        >
          <Reuse />
        </Lesson>
      </div>
    </Section>
  );
}

export function ErrorsSection() {
  return (
    <Section id="errors">
      <Intro title="See every expected error." centered>
        If CanWrite denies access, Rename never runs. The caller gets
        AccessDenied without a single return in RenameProject.
      </Intro>
      <Simulation />
      <div className="mt-8 flex flex-col gap-4 lg:flex-row lg:items-end lg:justify-between lg:gap-16">
        <p className="text-cc-ink text-body max-w-2xl text-pretty">
          Foam includes each expected error in the result type. Miss one in your
          switch expression and the compiler warns you. Unexpected exceptions
          can still happen.
        </p>
        <ArrowLink href="/docs/foam/errors" className="shrink-0">
          Handle errors
        </ArrowLink>
      </div>
    </Section>
  );
}

export function ProofSection() {
  return (
    <Section>
      <Intro title="Prove that the check runs.">
        At build time, Foam checks every path to Rename. Did CanWrite check the
        very project you’re about to rename?
      </Intro>
      <Lesson
        title="Say which check a step needs"
        text="An empty class you name Writable connects the check to the write that needs it."
      >
        <Contract />
      </Lesson>
      <div className="mt-14">
        <Lesson
          title="Foam checks every path to Rename"
          text="Try removing the check or passing a different project."
        >
          <PathProof />
        </Lesson>
      </div>
      <div className="mt-8 flex flex-col gap-4 lg:flex-row lg:items-end lg:justify-between lg:gap-16">
        <p className="text-cc-ink text-body max-w-2xl text-pretty">
          Foam checks the steps you combine in an operation. Running Rename on
          its own bypasses that check. Test CanWrite to make sure it makes the
          right decision.
        </p>
        <ArrowLink href="/docs/foam/conditions" className="shrink-0">
          Require a check
        </ArrowLink>
      </div>
    </Section>
  );
}

export function ExamplesSection() {
  return (
    <Section>
      <Intro title="Retry, time out, run in parallel." centered>
        Choose an outcome and follow the steps as they run, wait, or stop.
      </Intro>
      <Explorer />
    </Section>
  );
}

export function AgentSection() {
  return (
    <Section>
      <Intro title="Built for coding agents.">
        If a coding agent drops CanWrite during a refactor, the build fails. The
        message names the unchecked value and suggests a fix.
      </Intro>
      <AgentMessage />
      <div className="mt-8 flex flex-col gap-4 lg:flex-row lg:items-end lg:justify-between lg:gap-16">
        <p className="text-cc-ink text-body max-w-2xl text-pretty">
          Each Foam package includes an agent skill, guides, and a reference for
          build errors, all for that version of Foam.
        </p>
        <ArrowLink href="/docs/foam/diagnostics/foam401" className="shrink-0">
          Read the page for this error
        </ArrowLink>
      </div>
    </Section>
  );
}

interface HostProps {
  readonly icon: ReactNode;
  readonly name: string;
  readonly children: ReactNode;
  readonly code: string;
}

function Host({ icon, name, children, code }: HostProps) {
  return (
    <li className="border-cc-card-border grid items-center gap-6 border-t py-10 first:border-t-0 first:pt-0 lg:grid-cols-2 lg:gap-12">
      <div className="flex items-center gap-6">
        <span className="flex w-16 shrink-0 justify-center">{icon}</span>
        <div>
          <h3 className="font-heading text-cc-heading text-h5">{name}</h3>
          <p className="text-cc-ink text-body mt-2">{children}</p>
        </div>
      </div>
      <div className="min-w-0">
        <CSharpSnippet code={code} fit />
      </div>
    </li>
  );
}

interface PlannedHostProps {
  readonly name: string;
  readonly code: string;
}

function PlannedHost({ name, code }: PlannedHostProps) {
  return (
    <div className="min-w-0">
      <h4 className="text-cc-ink text-body mb-3">{name}</h4>
      <CSharpSnippet code={code} fit />
    </div>
  );
}

export function HostingSection() {
  return (
    <Section>
      <Intro title="Run it in your app.">
        Run an operation in your request handler or send it as a message through
        the Mocha mediator.
      </Intro>
      <ul>
        <Host
          icon={<DrinkIcon Icon={Foam} name="Foam" base={72} />}
          name="Any .NET app"
          code={EXECUTOR_HOST}
        >
          Register Foam, inject IStepExecutor, and run a step.
        </Host>
        <Host
          icon={<DrinkIcon Icon={Mocha} name="Mocha" base={72} />}
          name="Mocha"
          code={MOCHA_HOST}
        >
          Mark a step as a query or a command. Foam generates the handler.
        </Host>
      </ul>
      <div className="border-cc-card-border border-t pt-10">
        <h3 className="font-heading text-cc-heading text-h5 mb-6 flex items-center gap-3">
          Return a step from a resolver or an endpoint <SoonTag />
        </h3>
        <div className="grid gap-8 lg:grid-cols-2">
          <PlannedHost name="Hot Chocolate" code={HOT_CHOCOLATE_HOST} />
          <PlannedHost name="Minimal APIs" code={MINIMAL_API_HOST} />
        </div>
      </div>
    </Section>
  );
}

export function PlanSection() {
  return (
    <Section>
      <Intro
        title={
          <>
            Read the plan before it runs. <SoonTag />
          </>
        }
      >
        You’ll be able to inspect the steps in an operation. Replacing one in a
        test already works.
      </Intro>
      <PlanExplorer />
      <div className="mt-8 flex lg:justify-end">
        <ArrowLink href="/docs/foam/testing#replace-a-step">
          Replace a step in a test
        </ArrowLink>
      </div>
    </Section>
  );
}

export function StartSection() {
  return (
    <Section>
      <div className="relative isolate grid place-items-center text-center sm:min-h-[32.5rem]">
        <BubbleArt className="absolute top-1/2 left-1/2 -z-10 size-[26rem] -translate-x-1/2 -translate-y-1/2 sm:size-[32.5rem]" />
        <div className="pt-20 pb-10">
          <h2 className="font-heading text-cc-heading text-h4 sm:text-h3 text-balance">
            Start with one step.
          </h2>
          <p className="text-cc-ink mx-auto mt-5 max-w-[17rem] text-base text-balance sm:max-w-sm">
            Foam needs the .NET&nbsp;11 SDK and isn’t on NuGet yet. Explore the
            API in the docs.
          </p>
          <ButtonRow className="mt-8">
            <SolidButton href="/docs/foam/first-step">
              Write your first step
            </SolidButton>
            <OutlineButton href="/docs/foam">Read the docs</OutlineButton>
          </ButtonRow>
        </div>
      </div>
    </Section>
  );
}
