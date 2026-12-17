name=Alibaba Cloud Linux
versions=4,3
format=rpm
manager=dnf
image=alibaba-cloud-linux-${version}-registry.cn-hangzhou.cr.aliyuncs.com/alinux${version}/alinux${version}:latest
runtime=system

[bootstrap]
engine=moby,docker,docker-ce
compose=docker-compose-plugin
collection=import

[release]
ID=alinux
VERSION_ID=${version}

[versions 4 release]
ALINUX_MINOR_ID=0
PLATFORM_ID=platform:alnx4

[versions 3 release]
ALINUX_MINOR_ID=2104
PLATFORM_ID=platform:al8
