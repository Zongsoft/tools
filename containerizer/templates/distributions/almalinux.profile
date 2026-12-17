name=AlmaLinux
versions=9,10
format=rpm
manager=dnf
image=docker.io/library/almalinux:${version}
runtime=rhel/${version}

[bootstrap]
engine=docker-ce
compose=docker-compose-plugin
collection=automatic
repository=centos

[versions 10]
runtime=system

[release]
ID=almalinux
VERSION_ID=${version}.*
