name=Red Hat Enterprise Linux
versions=9,10
aliases=redhat
format=rpm
manager=dnf
image=registry.access.redhat.com/ubi${version}/ubi:latest
runtime=rhel/${version}

[bootstrap]
engine=docker-ce
compose=docker-compose-plugin
collection=import

[versions 10]
runtime=system

[release]
ID=rhel
VERSION_ID=${version}.*
