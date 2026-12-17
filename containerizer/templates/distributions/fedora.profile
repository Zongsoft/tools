name=Fedora
versions=45,44
format=rpm
manager=dnf
image=docker.io/library/fedora:${version}
runtime=system

[bootstrap]
engine=docker-ce
compose=docker-compose-plugin
collection=import

[release]
ID=fedora
VERSION_ID=${version}
