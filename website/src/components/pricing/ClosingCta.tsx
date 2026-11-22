import { Band } from "@/src/components/Band";
import { ButtonRow } from "@/src/components/ButtonRow";
import { SectionHeading } from "@/src/components/SectionHeading";
import { OutlineButton, SolidButton } from "@/src/design-system/Button";
import { textLanguage } from "@/src/i18n/locale";
import strings from "./ClosingCta.strings";

/**
 * The closing call to action: a bordered band with a spectrum hairline and a
 * soft teal glow, restating the free offer and pointing to sign-up and docs.
 */
export function ClosingCta() {
  return (
    <Band skin="spectrum" layout="centered" className="mt-24 mb-10 sm:mt-28">
      <SectionHeading
        align="center"
        size="lg"
        title={strings.title}
        description={strings.description}
      />
      <ButtonRow align="center" className="mt-8">
        <SolidButton
          href="https://nitro.chillicream.com"
          {...textLanguage(strings.start)}
        >
          {strings.start}
        </SolidButton>
        <OutlineButton href="/docs/nitro" {...textLanguage(strings.docs)}>
          {strings.docs}
        </OutlineButton>
      </ButtonRow>
      <p
        className="text-cc-ink-dim mt-6 font-mono text-xs"
        {...textLanguage(strings.note)}
      >
        {strings.note}
      </p>
    </Band>
  );
}
