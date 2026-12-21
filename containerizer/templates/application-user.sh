#!/bin/sh
set -eu

fail() {
	printf '%s\n' "containerizer-user: $*" >&2
	exit 1
}

# Check each existing path component before mkdir or any ownership change.
check_path() {
	case "$1" in
		/|*//*|*/../*|*/..|*/./*|*/.) fail "invalid directory: $1" ;;
		/*) ;;
		*) fail "invalid directory: $1" ;;
	esac
	parent=$1
	while [ -n "$parent" ]; do
		[ ! -L "$parent" ] || fail "symbolic link: $parent"
		[ ! -e "$parent" ] || [ -d "$parent" ] || fail "not a directory: $parent"
		parent=${parent%/*}
	done
}

# A package cannot claim a populated directory from the base system.
if [ "$1" = check ]; then
	shift
	for path do
		check_path "$path"
		if [ -d "$path" ]; then
			found=$(find "$path" -mindepth 1 -print -quit)
			[ -z "$found" ] || fail "directory already in use: $path"
		fi
	done
	exit 0
fi

mode=$1
owner=$2
uid=${owner%:*}
gid=${owner#*:}
shift 2

# Minimal RPM and DEB roots need not include useradd or groupadd.
if [ "$mode" = create ]; then
	check_path /etc
	for file in /etc/passwd /etc/group; do
		[ -f "$file" ] && [ ! -L "$file" ] && [ "$(stat -c %h "$file")" = 1 ] || fail "$file"
	done

	has_group=no
	while IFS=: read -r name password id members; do
		if [ "$name" = app ] || [ "$id" = "$gid" ]; then
			[ "$name:$id:$has_group" = "app:$gid:no" ] || fail "group conflict: app / $gid"
			has_group=yes
		fi
	done < /etc/group

	has_user=no
	while IFS=: read -r name password id primary comment home shell; do
		if [ "$name" = app ] || [ "$id" = "$uid" ] || [ "$home" = /home/app ]; then
			[ "$name:$id:$primary:$home:$has_user" = "app:$uid:$gid:/home/app:no" ] || fail "account conflict: app / $owner"
			case "$shell" in
				*/nologin|*/false) ;;
				*) fail "app has a login shell" ;;
			esac
			has_user=yes
		fi
	done < /etc/passwd

	check_path /home/app
	if [ "$has_user" = no ]; then
		[ ! -e /home/app ] || fail "home already in use: /home/app"
		printf 'app:!:%s:%s::/home/app:/sbin/nologin\n' "$uid" "$gid" >> /etc/passwd
	fi
	if [ "$has_group" = no ]; then
		printf 'app:!:%s:\n' "$gid" >> /etc/group
	fi
	mkdir -p /home/app
	chown "+$uid:+$gid" /home/app
	chmod 0700 /home/app
fi

for path do
	check_path "$path"
	mkdir -p "$path"
	# Never follow a link or change an inode shared with another directory.
	invalid=$(find "$path" -xdev \( ! -type d ! -type f -o -type f -links +1 -o -perm /6000 \) -print -quit)
	[ -z "$invalid" ] || fail "unsafe entry: $invalid"
	find "$path" -xdev -exec chown -h "+$uid:+$gid" {} + -exec chmod u+rwX {} +
done
