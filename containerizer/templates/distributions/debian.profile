name=Debian
versions=13,12
format=deb
manager=apt
relabel=false
image=docker.io/library/debian:${version}
runtime=debian/${version}

[bootstrap]
engine=docker-ce
compose=docker-compose-plugin
collection=automatic
repository=debian

[release]
ID=debian
VERSION_ID=${version}
