#!/bin/sh
set -eu
repository="${1:?Docker repository is required}"
case "$repository" in *[!a-z0-9_-]*) exit 3 ;; esac
shift
test "$#" -gt 0
dnf install -y dnf-plugins-core ca-certificates createrepo_c
dnf config-manager --add-repo "https://download.docker.com/linux/$repository/docker-ce.repo"
mkdir -p /delivery
printf '%s\n' "$@" > /delivery/requirements.txt
dnf download --resolve --alldeps --destdir=/delivery "$@"
createrepo_c /delivery
: > /delivery/metadata.tsv
for package in /delivery/*.rpm; do
	filename="${package##*/}"
	name="$(rpm -qp --qf '%{NAME}' "$package")"
	version="$(rpm -qp --qf '%{VERSION}-%{RELEASE}' "$package")"
	architecture="$(rpm -qp --qf '%{ARCH}' "$package")"
	url="$(dnf -q repoquery --location "$name-$version.$architecture" | head -n 1)"
	test -n "$url"
	depends="$(rpm -qp --requires "$package" | tr '\n\t' '; ')"
	printf '%s\t%s\t%s\t%s\t%s\t%s\n' "$filename" "$name" "$version" "$architecture" "$url" "$depends" >> /delivery/metadata.tsv
done
