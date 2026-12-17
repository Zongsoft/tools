name=Amazon Linux
versions=2023
aliases=amzn,amazonlinux
format=rpm
manager=dnf
image=docker.io/library/amazonlinux:${version}
runtime=system

[bootstrap]
engine=docker,docker-ce
compose=docker-compose-plugin
collection=import

[release]
ID=amzn
VERSION_ID=${version}
