# Derives the redirects of the Chinese site under /zh-cn from redirects.conf:
#
#   sed -E -f redirects.sed conf.d/redirects.conf > zh-cn/redirects.conf
#
# Every pattern "^/x" becomes "^/zh-cn/x". A target that ends in a file
# extension is a file of public/, which is served from the root, and stays as
# it is. The target "/" becomes "/zh-cn", and every other target "/y" becomes
# "/zh-cn/y". One command per line, so every sed reads the script alike.
/^rewrite[[:space:]]/!d
s#^rewrite[[:space:]]+("?)\^/([^[:space:]]*)[[:space:]]+(/[^[:space:]]*\.[[:alnum:]]+)[[:space:]]+#rewrite \1^/zh-cn/\2 \3 #
t
s#^rewrite[[:space:]]+("?)\^/([^[:space:]]*)[[:space:]]+/[[:space:]]+#rewrite \1^/zh-cn/\2 /zh-cn #
t
s#^rewrite[[:space:]]+("?)\^/([^[:space:]]*)[[:space:]]+/#rewrite \1^/zh-cn/\2 /zh-cn/#
