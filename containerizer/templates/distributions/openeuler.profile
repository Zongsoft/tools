name=openEuler
versions=24.03,22.03
format=rpm
manager=dnf
image=docker.io/openeuler/openeuler:${version}-lts-sp4
runtime=system

[bootstrap]
engine=docker-engine,docker-ce
compose=docker-compose-plugin
collection=import

[release]
ID=openEuler
VERSION_ID=${version}
