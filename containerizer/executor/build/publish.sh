#!/usr/bin/env bash
set -euo pipefail
source /.shared/native-aot.sh
prepare_native_aot "$@"

export CMAKE_TOOLCHAIN_FILE="$repository/executor/build/openssl.cmake"
unset PKG_CONFIG_SYSROOT_DIR PKG_CONFIG_LIBDIR
if [[ -n "$sysroot" ]]; then
	export PKG_CONFIG_SYSROOT_DIR="$sysroot" PKG_CONFIG_LIBDIR="$sysroot/usr/lib/pkgconfig"
fi
publish_native_aot "$repository/executor/src/Zongsoft.Tools.Containerizer.Executor.csproj" \
	-p:StaticExecutable=true -p:StaticOpenSslLinking=true

binary="$output/containerizer"
test -x "$binary"
verify_elf "$binary"
if ! grep -Eq 'FLAGS_1.*PIE' "$logs/dependencies.txt" ||
	grep -E 'INTERP|NEEDED|GLIBC_' "$logs/dependencies.txt"; then
	printf 'Expected a static 64-bit PIE for %s. See %s/dependencies.txt\n' "$rid" "$logs" >&2
	exit 1
fi
if [[ "$rid" = linux-x64 ]]; then
	"$binary" --protocol
	verify_diagnostics "$logs/diagnostic" "$binary" --invalid
fi

install_native_aot "$output"
