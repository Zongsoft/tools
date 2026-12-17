name=Anolis OS
versions=23,8
aliases=anolisos
format=rpm
manager=dnf
image=docker.io/openanolis/anolisos:${version}
runtime=system

[bootstrap]
engine=docker-ce,docker
compose=docker-compose-plugin
collection=import

[release]
ID=anolis
VERSION_ID=${version}

[versions 8 release]
VERSION_ID=${version}.*
