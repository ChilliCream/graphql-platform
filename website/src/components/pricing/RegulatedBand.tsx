import { Band } from "@/src/components/Band";
import { ButtonRow } from "@/src/components/ButtonRow";
import { CheckList } from "@/src/components/CheckList";
import { SectionHeading } from "@/src/components/SectionHeading";
import { OutlineButton, SolidButton } from "@/src/design-system/Button";
import { textLanguage } from "@/src/i18n/locale";
import strings from "./RegulatedBand.strings";

const REGULATED_POINTS: readonly string[] = [
  strings.points.procurement,
  strings.points.deployment,
  strings.points.dataLocation,
];

/**
 * The "regulated industry or air-gapped?" band: a short pitch for teams with
 * compliance constraints, with a checklist of what we handle and CTAs.
 */
export function RegulatedBand() {
  return (
    <Band
      skin="card"
      className="mt-24 sm:mt-28"
      labelledBy="regulated-heading"
      main={
        <div>
          <SectionHeading
            titleId="regulated-heading"
            eyebrow={strings.eyebrow}
            title={strings.title}
            description={strings.description}
          />
          <ButtonRow align="start" className="mt-6">
            <SolidButton
              href="/services/support/contact?subject=Sales&context=Private%20Nitro%20Deployment"
              {...textLanguage(strings.discuss)}
            >
              {strings.discuss}
            </SolidButton>
            <OutlineButton href="/platform" {...textLanguage(strings.explore)}>
              {strings.explore}
            </OutlineButton>
          </ButtonRow>
        </div>
      }
      aside={<CheckList variant="pill" items={REGULATED_POINTS} />}
    />
  );
}
