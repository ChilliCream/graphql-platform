import "./globals.css";
import type { Metadata, Viewport } from "next";
import { Josefin_Sans } from "next/font/google";
import { Analytics } from "@/src/components/Analytics";
import { AnalyticsScripts } from "@/src/components/AnalyticsScripts";
import { EnableSmoothScroll } from "@/src/components/EnableSmoothScroll";
import Footer from "@/src/components/Footer";
import Header from "@/src/components/Header";
import { StructuredData } from "@/src/components/StructuredData";
import { WebVitals } from "@/src/components/WebVitals";
import {
  SITE_NAME,
  SITE_TITLE,
  TITLE_TEMPLATE,
  TWITTER_HANDLE,
} from "@/src/helpers/site";
import { SITE_URL } from "@/src/helpers/siteUrl";
import { DEFAULT_LOCALE, LOCALES } from "@/src/i18n/config.mjs";
import { LANGUAGE_TAG, LOCALE, OTHER_LOCALES } from "@/src/i18n/locale";
import strings from "./layout.strings";

const josefinSans = Josefin_Sans({
  subsets: ["latin"],
  display: "swap",
  variable: "--font-josefin-sans",
});

export const metadata: Metadata = {
  metadataBase: new URL(SITE_URL),
  // Preview/staging deployments emit `<meta name="robots" content="noindex, nofollow">`.
  ...(process.env.NEXT_PUBLIC_NOINDEX === "true"
    ? { robots: { index: false, follow: false } }
    : {}),
  title: {
    default: SITE_TITLE,
    template: TITLE_TEMPLATE,
  },
  description: strings.description,
  applicationName: SITE_NAME,
  manifest: "/manifest.webmanifest",
  openGraph: {
    type: "website",
    siteName: SITE_NAME,
    ...(OTHER_LOCALES.length > 0
      ? { locale: LOCALES[LOCALE].openGraphLocale }
      : {}),
    url: SITE_URL,
    description: strings.description,
  },
  twitter: {
    card: "summary_large_image",
    site: TWITTER_HANDLE,
    description: strings.description,
  },
  // The feed of a site in another locale lists translated posts only, and
  // its blog index advertises it once it has one.
  ...(LOCALE === DEFAULT_LOCALE
    ? {
        alternates: {
          types: {
            "application/rss+xml": [
              { url: "/blog/rss.xml", title: strings.feedTitle },
            ],
          },
        },
      }
    : {}),
};

export const viewport: Viewport = {
  colorScheme: "dark",
  themeColor: "#0b0f1a",
};

export default function RootLayout({
  children,
}: Readonly<{
  children: React.ReactNode;
}>) {
  return (
    <html lang={LANGUAGE_TAG} className={`${josefinSans.variable} font-sans`}>
      <head>
        <link rel="preconnect" href="https://consent.cookiebot.com" />
        <link rel="preconnect" href="https://consentcdn.cookiebot.com" />
        <link rel="dns-prefetch" href="https://www.googletagmanager.com" />
        <StructuredData />
      </head>
      <body className="flex min-h-screen flex-col">
        <AnalyticsScripts />
        <EnableSmoothScroll />
        <Header />
        <main className="flex-1 overflow-x-clip">{children}</main>
        <Footer />
        <Analytics />
        <WebVitals />
      </body>
    </html>
  );
}
