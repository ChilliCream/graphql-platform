# syntax=docker/dockerfile:1
FROM nginx:alpine

# The image serves one output directory, which is one origin: `out` holds the
# English site, with the Chinese site under zh-cn/ when it shares the origin.
# A Chinese site on an origin of its own is built with
#   --build-arg OUTPUT_DIRECTORY=out-zh-cn --build-arg MARKDOWN_SIDECARS=off
ARG OUTPUT_DIRECTORY=out
# `on` negotiates the Markdown sidecars of pages and sends their canonical and
# discovery Link headers. `off` is for a site that has no sidecars.
ARG MARKDOWN_SIDECARS=on

# replace stock config
RUN rm -f /etc/nginx/nginx.conf /etc/nginx/conf.d/default.conf

COPY ./nginx/nginx.conf /etc/nginx/nginx.conf
COPY ./nginx/conf.d /etc/nginx/conf.d
COPY ./nginx/zh-cn /etc/nginx/zh-cn
COPY ./nginx/markdown-sidecars/${MARKDOWN_SIDECARS}.conf /etc/nginx/markdown-sidecars.conf

# pre-built Next.js static export
COPY ./${OUTPUT_DIRECTORY} /usr/share/nginx/html

# A web root with zh-cn/ carries the Chinese site under that prefix: its
# redirects are derived from redirects.conf. Without it, the locations of that
# site are removed. default.conf includes whichever of the two files exists.
RUN if [ -d /usr/share/nginx/html/zh-cn ]; then \
        sed -E -f /etc/nginx/zh-cn/redirects.sed /etc/nginx/conf.d/redirects.conf \
            > /etc/nginx/zh-cn/redirects.conf; \
    else \
        rm /etc/nginx/zh-cn/locations.conf; \
    fi \
    && nginx -t

# pre-compress text assets so gzip_static can serve them
RUN find /usr/share/nginx/html -type f \
        \( -name '*.html' -o -name '*.css' -o -name '*.js' -o -name '*.mjs' \
           -o -name '*.json' -o -name '*.svg' -o -name '*.xml' -o -name '*.txt' \
           -o -name '*.md' \
           -o -name '*.map' -o -name '*.ico' -o -name '*.webmanifest' \) \
        -size +1024c \
        -exec gzip -9 -k -f {} \;

EXPOSE 80

HEALTHCHECK --interval=30s --timeout=3s --start-period=5s --retries=3 \
    CMD wget -q --spider http://127.0.0.1/ || exit 1
