name=TencentOS Server
versions=4
format=rpm
manager=dnf
image=docker.io/tencentos/tencentos${version}-minimal:latest
runtime=system

[bootstrap]
engine=moby,docker-ce
compose=docker-compose-plugin
collection=import

[release]
ID=tencentos
VERSION_ID=${version}
