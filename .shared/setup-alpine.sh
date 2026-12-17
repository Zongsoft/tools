#!/bin/sh
set -eu

# Run only in the dedicated Alpine x64 build container.
test "$(uname -m)" = x86_64
test -f /etc/alpine-release
test -d /aot

# Additional packages requested by the executor are installed for both architectures.
set -- musl-dev gcc g++ linux-headers zlib-dev "$@"
apk --timeout 60 --no-cache add --upgrade "$@" bash binutils build-base ca-certificates clang cmake curl file grep \
	gzip icu-data-full icu-libs krb5-libs lld llvm tar

# Use the target architecture's signing keys and never run target package scripts.
sysroot=/aot/sysroots/aarch64
mkdir -p "$sysroot/etc/apk/keys"
cp /usr/share/apk/keys/aarch64/* "$sysroot/etc/apk/keys/"
cp /etc/apk/repositories "$sysroot/etc/apk/repositories"
# The SDK detects the Alpine compiler triple from the target's /etc/os-release.
apk --timeout 60 --root "$sysroot" --arch aarch64 --no-cache --no-scripts --initdb add --upgrade alpine-release "$@"

sdk=11.0.100
if [ ! -d "/aot/dotnet/sdk/$sdk" ]; then
	work=$(mktemp -d /aot/.sdk.XXXXXXXX)
	trap 'rm -rf -- "$work"' EXIT
	archive="dotnet-sdk-$sdk-linux-musl-x64.tar.gz"
	curl -fsSL --connect-timeout 30 --retry 3 -o "$work/$archive" "https://builds.dotnet.microsoft.com/dotnet/Sdk/$sdk/$archive"
	printf '%s  %s\n' b6d042d4bd7a9a35f63648e33e1d0b39378d59bd488d306b9286f6a3e48ff605b4bd08902e3e4dd23ae489c7122d2b5d181077558124a63e98c3b03a56b24d21 "$work/$archive" | sha512sum -c
	mkdir -p "/aot/sdk-$sdk"
	tar -xzf "$work/$archive" -C "/aot/sdk-$sdk"
	ln -sfn "sdk-$sdk" /aot/dotnet
fi

/aot/dotnet/dotnet --info
clang --version
