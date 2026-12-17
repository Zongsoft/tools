name=Ubuntu
versions=22.04,24.04,26.04
format=deb
manager=apt
relabel=false
image=docker.io/library/ubuntu:${version}
runtime=ubuntu/${version}

[bootstrap]
engine=docker-ce
compose=docker-compose-plugin
collection=automatic
repository=ubuntu

[release]
ID=ubuntu
VERSION_ID=${version}
