name=CentOS Stream
versions=9,10
aliases=centos-stream
format=rpm
manager=dnf
image=quay.io/centos/centos:stream${version}
runtime=system

[bootstrap]
engine=docker-ce
compose=docker-compose-plugin
collection=automatic
repository=centos

[release]
ID=centos
VERSION_ID=${version}
