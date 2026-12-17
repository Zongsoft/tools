#!/bin/sh
set -eu
. /etc/os-release
repository="${1:?Docker repository is required}"
case "$repository" in *[!a-z0-9_-]*) exit 3 ;; esac
shift
test "$#" -gt 0
apt-get update
apt-get install -y --no-install-recommends ca-certificates curl gnupg
# Lock HTTPS URLs for later cache imports and online acquisition.
find /etc/apt -type f \( -name '*.list' -o -name '*.sources' \) -exec sed -i 's|http://archive.ubuntu.com/ubuntu|https://archive.ubuntu.com/ubuntu|g;s|http://security.ubuntu.com/ubuntu|https://security.ubuntu.com/ubuntu|g;s|http://deb.debian.org|https://deb.debian.org|g' {} +
install -m 0755 -d /etc/apt/keyrings
curl -fsSL "https://download.docker.com/linux/$repository/gpg" -o /etc/apt/keyrings/docker.asc
printf 'deb [arch=%s signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/%s %s stable\n' "$(dpkg --print-architecture)" "$repository" "$VERSION_CODENAME" > /etc/apt/sources.list.d/docker.list
apt-get update
mkdir -p /delivery /delivery/partial
# An empty status database includes dependencies already installed in the resolver image.
apt-get -y --download-only --reinstall --no-install-recommends -o Dir::State::status=/dev/null -o Dir::Cache::archives=/delivery install "$@"
apt-get -y --print-uris --reinstall --no-install-recommends -o Dir::State::status=/dev/null -o Dir::Cache::archives=/tmp/uris install "$@" > /delivery/uris.txt
: > /delivery/metadata.tsv
for package in /delivery/*.deb; do
	filename="${package##*/}"
	url="$(awk -v file="$filename" '$2 == file { gsub(/\047/, "", $1); print $1; exit }' /delivery/uris.txt)"
	test -n "$url"
	name="$(dpkg-deb -f "$package" Package)"
	version="$(dpkg-deb -f "$package" Version)"
	architecture="$(dpkg-deb -f "$package" Architecture)"
	depends="$(dpkg-deb -f "$package" Pre-Depends Depends | tr '\n\t' '  ')"
	printf '%s\t%s\t%s\t%s\t%s\t%s\n' "$filename" "$name" "$version" "$architecture" "$url" "$depends" >> /delivery/metadata.tsv
done
rm -f /delivery/lock
rmdir /delivery/partial
