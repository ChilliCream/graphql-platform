"use client";

import Link from "next/link";
import { useState } from "react";
import { SolidButton } from "@/src/design-system/Button";
import { MobileDrawer } from "@/src/components/MobileDrawer";
import { BarsIcon } from "@/src/icons/Bars";
import { ChilliCream } from "@/src/icons/ChilliCream";
import { XmarkIcon } from "@/src/icons/Xmark";
import { textLanguage } from "@/src/i18n/locale";
import { LanguageSwitcher } from "./LanguageSwitcher";
import strings from "./MobileNav.strings";
import { Search } from "./Search";

type Item = { href: string; label: string };

interface MobileNavProps {
  items: Item[];
  demoHref: string;
  nitroHref: string;
}

export function MobileNav({ items, demoHref, nitroHref }: MobileNavProps) {
  const [open, setOpen] = useState(false);

  return (
    <>
      <div className="flex items-center gap-2 min-[1060px]:hidden">
        <Search
          ariaLabel={strings.search}
          className="text-cc-heading flex h-full items-center px-2"
        />
        <button
          type="button"
          aria-label={strings.open}
          aria-expanded={open}
          onClick={() => setOpen(true)}
          className="text-cc-heading flex h-full items-center px-2"
          {...textLanguage(strings.open)}
        >
          <BarsIcon className="h-5 w-5 fill-current" />
        </button>
      </div>

      <MobileDrawer
        side="full"
        breakpoint="min-[1060px]"
        open={open}
        onOpenChange={setOpen}
        header={
          <div className="border-cc-white/10 flex h-18 flex-none items-center justify-between border-b px-4">
            <Link
              href="/"
              aria-label={strings.home}
              onClick={() => setOpen(false)}
              className="text-cc-heading flex h-full items-center"
              {...textLanguage(strings.home)}
            >
              <ChilliCream className="h-8 w-8 fill-current" />
            </Link>
            <button
              type="button"
              aria-label={strings.close}
              onClick={() => setOpen(false)}
              className="text-cc-heading flex h-full items-center px-2"
              {...textLanguage(strings.close)}
            >
              <XmarkIcon className="h-5 w-5 fill-current" />
            </button>
          </div>
        }
      >
        <ol className="m-0 flex flex-1 list-none flex-col overflow-y-auto p-0">
          {items.map((item) => (
            <li key={item.href} className="flex">
              <Link
                href={item.href}
                onClick={() => setOpen(false)}
                className="border-cc-white/10 text-cc-heading flex h-18 w-full items-center border-b px-6 text-lg font-medium no-underline"
                {...textLanguage(item.label)}
              >
                {item.label}
              </Link>
            </li>
          ))}
          <li className="flex flex-none items-center justify-center gap-6 px-6 py-8">
            <Link
              href={demoHref}
              onClick={() => setOpen(false)}
              className="text-cc-heading text-sm font-medium no-underline"
              {...textLanguage(strings.contact)}
            >
              {strings.contact}
            </Link>
            <SolidButton
              href={nitroHref}
              className="h-10 py-0"
              {...textLanguage(strings.launchNitro)}
            >
              {strings.launchNitro}
            </SolidButton>
            <LanguageSwitcher className="text-cc-heading text-sm font-medium no-underline" />
          </li>
        </ol>
      </MobileDrawer>
    </>
  );
}

export type MobileNavItem = Item;
