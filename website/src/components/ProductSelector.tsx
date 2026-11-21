import { Dropdown, DropdownItem } from "../design-system/Dropdown";
import { PRODUCTS } from "@/src/data/products";
import { textLanguage } from "@/src/i18n/locale";
import strings from "./ProductSelector.strings";

type ProductSelectorProps = {
  activeSlug: string;
};

export function ProductSelector({ activeSlug }: ProductSelectorProps) {
  const active = PRODUCTS.find((p) => p.slug === activeSlug) ?? PRODUCTS[0];

  return (
    <Dropdown
      className="w-full"
      panelClassName="p-1"
      trigger={
        <span className="flex flex-col">
          <span
            className="text-cc-ink-dim text-xs font-semibold tracking-wide uppercase"
            {...textLanguage(strings.label)}
          >
            {strings.label}
          </span>
          <span
            className="text-cc-ink text-sm font-semibold"
            {...textLanguage(active.title)}
          >
            {active.title}
          </span>
        </span>
      }
    >
      <ul className="m-0 flex list-none flex-col p-0">
        {PRODUCTS.map((product) => (
          <DropdownItem
            key={product.slug}
            href={`/docs/${product.slug}`}
            active={product.slug === active.slug}
            description={product.description}
          >
            {product.title}
          </DropdownItem>
        ))}
      </ul>
    </Dropdown>
  );
}
