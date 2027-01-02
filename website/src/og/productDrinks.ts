import type { ComponentType, CSSProperties } from "react";

import { Foam } from "@/src/icons/Foam";
import { Fusion } from "@/src/icons/Fusion";
import { HotChocolate } from "@/src/icons/HotChocolate";
import { Mocha } from "@/src/icons/Mocha";
import { Nitro } from "@/src/icons/Nitro";
import { Skills } from "@/src/icons/Skills";
import { StrawberryShake } from "@/src/icons/StrawberryShake";

export interface ProductDrink {
  readonly Icon: ComponentType<{ style?: CSSProperties }>;
  /** Intrinsic height / width, so an icon can keep its aspect ratio. */
  readonly aspect: number;
}

/** Maps a product slug to its drink icon. */
export const PRODUCT_DRINKS: Record<string, ProductDrink> = {
  hotchocolate: { Icon: HotChocolate, aspect: 1.424 },
  nitro: { Icon: Nitro, aspect: 1.787 },
  strawberryshake: { Icon: StrawberryShake, aspect: 1.847 },
  fusion: { Icon: Fusion, aspect: 1.424 },
  mocha: { Icon: Mocha, aspect: 1.424 },
  foam: { Icon: Foam, aspect: 1.424 },
  skills: { Icon: Skills, aspect: 1 },
};
