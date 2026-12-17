#!/usr/bin/env bash
# Sourced by each executor's publish.sh in its Alpine build container.
prepare_native_aot() {
	rid="${1:?Specify linux-x64 or linux-arm64}"
	configuration="${2:-Release}"
	case "$rid" in
		linux-x64) cpu=x86_64; machine=X86-64; sysroot= ;;
		linux-arm64) cpu=aarch64; machine=AArch64; sysroot=/aot/sysroots/aarch64 ;;
		*) printf 'Unsupported runtime: %s\n' "$rid" >&2; exit 2 ;;
	esac
	case "$configuration" in
		Debug|Release) ;;
		*) printf 'Unsupported configuration: %s\n' "$configuration" >&2; exit 2 ;;
	esac

	export DOTNET_ROOT=/aot/dotnet DOTNET_PROCESSOR_COUNT="${DOTNET_PROCESSOR_COUNT:-2}" DOTNET_NOLOGO=1
	export PATH="$DOTNET_ROOT:$PATH"
	repository="$(cd "$(dirname "${BASH_SOURCE[1]}")/../.." && pwd)"
	destination="$repository/executor/src/bin/$configuration/net11.0/$rid"
	logs="$destination/logs"
	mkdir -p "$logs"
	: > "$logs/elf.txt"
	: > "$logs/dependencies.txt"

	# Always relink against the current native libraries.
	artifacts=$(mktemp -d "/aot/$rid.XXXXXXXX")
	trap 'rm -rf -- "$artifacts"' EXIT
	output="$artifacts/publish"
}

publish_native_aot() {
	local project="$1"
	shift
	if [[ -n "$sysroot" ]]; then
		set -- "$@" "-p:SysRoot=$sysroot" -p:ObjCopyName=llvm-objcopy
	fi

	dotnet publish "$project" -c "$configuration" -r "linux-musl-${rid#linux-}" --self-contained \
		--artifacts-path "$artifacts" -o "$output" -p:ZongsoftGuidelinesSynchronization= -p:ZongsoftCodeStyleStrict=true \
		-p:LinkerFlavor=lld -p:StripSymbols=true -p:TrimmerSingleWarn=false -p:IlcSingleWarn=false "$@" 2>&1 | tee "$logs/publish.log"
}

verify_elf() {
	local binary="$1"
	file "$binary" | tee -a "$logs/elf.txt"
	LC_ALL=C readelf -WhldV "$binary" > "$artifacts/elf"
	printf '\n%s\n' "$binary" >> "$logs/dependencies.txt"
	cat "$artifacts/elf" >> "$logs/dependencies.txt"
	if ! grep -Eq "Machine:.*$machine" "$artifacts/elf" || ! grep -Eq 'Class:.*ELF64' "$artifacts/elf"; then
		printf 'Expected a 64-bit %s ELF file: %s\n' "$cpu" "$binary" >&2
		exit 1
	fi
}

install_native_aot() {
	mkdir -p "$destination/publish" "$destination/symbols"
	for symbol in "$output"/*.{dbg,pdb,dwo}; do
		[[ ! -f "$symbol" ]] || mv "$symbol" "$destination/symbols/"
	done
	# Do not leave libraries from a previous runtime in the tool package.
	find "$destination/publish" -mindepth 1 -maxdepth 1 -exec rm -rf -- {} +
	cp -a "$1/." "$destination/publish/"
}

# Exercise the native entry point and both resource sets on the build architecture.
verify_diagnostics() {
	local output="$1" locale file code
	shift
	for locale in C zh_CN.UTF-8; do
		file="$output.txt"
		if [[ "$locale" = zh_CN.UTF-8 ]]; then
			file="$output.zh-Hans.txt"
		fi

		code=0
		LC_ALL="$locale" "$@" > "$file" 2>&1 || code=$?
		if [[ "$code" != 2 || ! -s "$file" ]]; then
			printf 'Unexpected diagnostic exit code %s or empty output for %s\n' "$code" "$locale" >&2
			cat "$file" >&2
			return 1
		fi
	done

	# A locale warning alone can make two otherwise identical messages differ.
	if ! LC_ALL=C.UTF-8 grep -Pq '\p{Han}' "$output.zh-Hans.txt" || LC_ALL=C.UTF-8 grep -Pq '\p{Han}' "$output.txt"; then
		printf 'Missing localized diagnostic for %s\n' "$1" >&2
		return 1
	fi
}
