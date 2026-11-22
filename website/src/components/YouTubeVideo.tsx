import { BrokenMedia } from "@/src/design-system/BrokenMedia";
import { youtubeWatchUrl } from "@/src/helpers/youtube";
import { RESTRICTED_NETWORK, textLanguage } from "@/src/i18n/locale";
import { VideoFacade } from "./VideoFacade";
import { YouTubePlayButton } from "./YouTubePlayButton";
import { YouTubePoster } from "./YouTubePoster";
import strings from "./YouTubeVideo.strings";

const ID_RE = /^[a-zA-Z0-9_-]{11}$/;
const POSTER_SIZES = "(min-width: 768px) 768px, 100vw";
const POSTER_CLASS =
  "h-full w-full object-cover transition-transform duration-300 group-hover:scale-[1.02]";

interface YouTubeVideoProps {
  /** 11-character YouTube video id. */
  readonly videoId: string;
  /** Visually hidden label for the play button. */
  readonly playlabel?: string;
  /**
   * Loads the player without a click once the visitor has given marketing
   * consent. For pages whose main content is the video.
   */
  readonly autoload?: boolean;
  /** Poster `sizes` hint; defaults to a content-column width. */
  readonly sizes?: string;
  /** Spacing and corner-radius classes for the outer frame. */
  readonly className?: string;
}

/**
 * Embeds a YouTube video as a click-to-load facade. Resolves the self-hosted,
 * optimized poster (AVIF/WebP) for the id at build time, renders it here, and
 * hands it to the client <VideoFacade>, which only loads the player iframe once
 * the visitor has given marketing consent (on click, or with `autoload`
 * without a click).
 *
 * A site on a restricted network renders the poster as a link that opens the
 * video on YouTube in a new tab, and no player.
 */
export function YouTubeVideo({
  videoId,
  playlabel,
  autoload = false,
  sizes = POSTER_SIZES,
  className = "my-6 rounded-md",
}: YouTubeVideoProps) {
  if (!ID_RE.test(videoId)) {
    return <BrokenMedia message="This video couldn't be loaded." />;
  }

  const poster = (
    <YouTubePoster videoId={videoId} sizes={sizes} className={POSTER_CLASS} />
  );

  return (
    <div className={`ring-cc-card-border overflow-hidden ring-1 ${className}`}>
      {RESTRICTED_NETWORK ? (
        <a
          href={youtubeWatchUrl(videoId)}
          target="_blank"
          rel="noopener noreferrer"
          aria-label={strings.watch}
          className="group bg-cc-black relative block aspect-video w-full overflow-hidden"
          {...textLanguage(strings.watch)}
        >
          {poster}
          <YouTubePlayButton />
        </a>
      ) : (
        <VideoFacade
          videoId={videoId}
          playlabel={playlabel}
          autoload={autoload}
        >
          {poster}
        </VideoFacade>
      )}
    </div>
  );
}
