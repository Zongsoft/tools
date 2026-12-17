name=Oracle Linux
versions=9,10
aliases=ol,oraclelinux
format=rpm
manager=dnf
image=docker.io/library/oraclelinux:${version}
runtime=system

[bootstrap]
engine=docker-ce
compose=docker-compose-plugin
collection=import

[release]
ID=ol
VERSION_ID=${version}.*
