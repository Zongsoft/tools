#!/usr/bin/env bash
set -euo pipefail
source /.shared/native-aot.sh
prepare_native_aot "$@"
project="$repository/executor/src/Zongsoft.Tools.Migrator.Executor.csproj"

# The Full package supplies glibc binaries on Linux. Use the matching upstream musl build.
install_duckdb() {
	local version arch digest archive
	version=$(dotnet msbuild "$project" -nologo -getProperty:DuckDBVersion -p:Configuration="$configuration" -p:ZongsoftGuidelinesSynchronization=)
	case "$rid" in
		linux-x64)
			arch=amd64
			digest=424f275a84cd488eb65329d4b33265f9fae93212396ab40c8048fc2f3f07817f ;;
		linux-arm64)
			arch=arm64
			digest=800fc0217600d10cd4a74215a19df5e998393877f2a91e2b998c1cabdf75ba80 ;;
	esac
	archive="/aot/duckdb/$version/libduckdb-linux-$arch-musl.zip"
	if [[ ! -f "$archive" ]]; then
		mkdir -p "${archive%/*}"
		curl -fsSL --connect-timeout 30 --retry 3 -o "$artifacts/duckdb.zip" \
			"https://github.com/duckdb/duckdb/releases/download/v$version/${archive##*/}"
		printf '%s  %s\n' "$digest" "$artifacts/duckdb.zip" | sha256sum -c
		mv "$artifacts/duckdb.zip" "$archive"
	else
		printf '%s  %s\n' "$digest" "$archive" | sha256sum -c
	fi
	unzip -p "$archive" libduckdb.so > "$runtime/libduckdb.so"
}

verify_runtime() {
	local binary dependency
	for binary in "$runtime/$runner" "$runtime/ld-musl" "$runtime"/*.so*; do
		verify_elf "$binary"
		# musl provides libc itself. Every other NEEDED entry must resolve inside the bundle.
		while read -r dependency; do
			case "$dependency" in
				libc.so|"libc.musl-$cpu.so.1") ;;
				*) [[ -f "$runtime/$dependency" ]] || {
					printf 'Missing dependency %s for %s\n' "$dependency" "$binary" >&2
					exit 1
				} ;;
			esac
		done < <(awk -F '[][]' '/\(NEEDED\)/ {print $2}' "$artifacts/elf")
	done
	grep -F "Requesting program interpreter: /lib/ld-musl-$cpu.so.1" "$logs/dependencies.txt"
	if [[ "$rid" = linux-x64 ]]; then
		ICU_DATA="$runtime" verify_diagnostics "$logs/usage" "$runtime/ld-musl" --library-path "$runtime" "$runtime/$runner"
	fi
}

publish_native_aot "$project"
runtime="$artifacts/runtime"
runner=Zongsoft.Tools.Migrator.Executor
mkdir -p "$runtime"
cp "$output/$runner" "$output/libe_sqlite3.so" "$runtime/"
install_duckdb
cp -L "$sysroot/lib/ld-musl-$cpu.so.1" "$runtime/ld-musl"
cp -L "$sysroot/usr/lib/"{libstdc++.so.6,libgcc_s.so.1,libssl.so.3,libcrypto.so.3,libz.so.1} \
	"$sysroot/usr/lib/"lib{icudata,icuuc,icui18n}.so.[0-9][0-9] "$sysroot/usr/share/icu/"*/icudt*l.dat "$runtime/"
cp -R "$repository/executor/build/licenses" "$runtime/"
chmod 755 "$runtime/ld-musl" "$runtime/$runner"
verify_runtime
install_native_aot "$runtime"
