#!/bin/sh
# Run in an isolated Linux environment with the two locally built maker DLLs.
set -eu

if [ "$#" -ne 2 ]; then
	echo "Usage: sh verify-packages.sh <packager.dll> <containerizer.dll>" >&2
	exit 1
fi

packager=$(realpath "$1")
containerizer=$(realpath "$2")
test -f "$packager" && test -f "$containerizer" || exit 1
case "$(uname -m)" in
	x86_64) arch=x64; other=arm64 ;;
	aarch64) arch=arm64; other=x64 ;;
	*) echo "Expected Linux x64 or ARM64" >&2; exit 1 ;;
esac

work=$(mktemp -d /tmp/zongsoft-packages.XXXXXXXX)
trap 'rm -rf -- "$work"' EXIT
cd "$work"
printf '%s\n' 'assembly' >example.dll
printf '%s\n' '{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' >example.runtimeconfig.json
printf '%s\n' '{"runtimeOptions":{"frameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.0"},{"name":"Microsoft.AspNetCore.App","version":"10.0.0"}]}}' >web.runtimeconfig.json
printf '%s\n' 'preload' >helper.js
printf '%s\n' 'entry' >server.mjs
printf '%s\n' 'archive' >api.jar
printf '\377\376' >payload.bin
: >empty.txt
printf '%s\n' 'plain text' >invalid
printf '%s\n' '#!/bin/sh' 'exit 0' >script
printf '%s\n' '#!/usr/bin/env python3' 'pass' >env-worker
cp /usr/bin/true program
printf '%s\n' '[Service]' 'WorkingDirectory=/opt/zongsoft/server/bin' 'ExecStart=./publish --start' >relative.service
printf '%s\n' '[Service]' 'ExecStart=/bin/false' >helper.service
printf '%s\n' '[Service]' 'WorkingDirectory=/opt/zongsoft/server/bin' 'ExecStart=java com.example.Main -jar api.jar' >main.service
printf '%s\n' '[Service]' 'WorkingDirectory=/opt/zongsoft/server/bin' 'ExecStart=dotnet ./missing.dll' >missing.service
printf '%s\n' '[Service]' 'WorkingDirectory=/opt/zongsoft/server/bin' 'ExecStartPre=/usr/bin/echo \' \
	'# continued argument' 'ExecStart=/opt/zongsoft/server/bin/worker' >continued.service
printf '%s\n' '[Service]' 'WorkingDirectory=/opt/zongsoft/server/bin' 'ExecStart=dotnet app.dll' \
	'Environment=DOTNET_ROLL_FORWARD=Major' >policy.service
printf '%s\n' '[Service]' 'WorkingDirectory=/opt/zongsoft/server/bin' 'ExecStart=python3 -u ./main.py' \
	'Environment="LABEL=two words" "PATH=/missing"' 'Environment=PATH=/opt/python/bin:/usr/bin' >backend@one.service
printf '\357\273\277' >static-bom.service
cat backend@one.service >>static-bom.service
printf '%s\n' 'User=2200' 'Group=2300' >>static-bom.service
cp static-bom.service dynamic-bom.service
printf '%s\n' 'DynamicUser=yes' >>dynamic-bom.service
cp static-bom.service file-env.service
printf '%s\n' 'EnvironmentFile=/etc/worker.env' >>file-env.service
cp backend@one.service invalid-env.service
printf '%s\n' 'Environment="LABEL=ok" "MISSING_VALUE"' >>invalid-env.service
printf '%s\n' 'print("ready")' >main.py
printf '%s\n' '{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"},"includedFrameworks":[]}}' >mixed.json
printf '%s\n' '{"runtimeOptions":{"rollForward":"Disable"}}' >dev.json
printf '%s\n' '[Service]' 'WorkingDirectory=/opt/zongsoft/server/bin' 'ExecStart=/opt/python/bin//python3 main.py' >normalized.service
printf '%s\n' '[Service]' 'Type=oneshot' 'WorkingDirectory=/opt/zongsoft/server/bin' 'ExecStart=/opt/zongsoft/server/bin/launch' >oneshot.service
printf '#!/bin/sh\r\nexit 0\r\n' >crlf

# Build a real Linux apphost and its single-file counterpart from the local SDK.
mkdir tiny packages
sdk=$(dotnet --version)
printf '%s\n' "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net${sdk%%.*}.0</TargetFramework></PropertyGroup></Project>" >tiny/worker.csproj
printf '%s\n' 'System.Console.WriteLine("worker");' >tiny/Program.cs
dotnet build tiny/worker.csproj --source ./packages -p:NuGetAudit=false -o regular -v:q
dotnet publish tiny/worker.csproj --source ./packages -p:PublishSingleFile=true --self-contained false -r "linux-$arch" \
	-p:EnableSingleFileAnalyzer=false -p:NuGetAudit=false -p:EnableRuntimePackDownload=false -o single -v:q
printf '%s\n' '[Service]' 'WorkingDirectory=/opt/zongsoft/server' 'Environment=PATH=/opt/zongsoft/server/bin:/usr/bin' 'ExecStart=launcher' >apphost.service

run() {
	expected=$1
	shift
	result=0
	"$@" >command.log 2>&1 || result=$?
	if [ "$result" -ne "$expected" ]; then
		cat command.log >&2
		echo "Expected $expected, got $result from $*" >&2
		exit 1
	fi
}

package() {
	output="$format-$1"
	shift
	case "$1" in
		--daemon:*.service) ;;
		*) set -- --daemon-directory:bin "$@" ;;
	esac
	run 0 dotnet "$packager" "$format" --source:. "--output:$output" --name:example --version:1.0.0 \
		--platform:Linux "--architecture:$arch" --install-path:/opt/zongsoft/server "$@"
	set -- "$output"/*."$extension"
	test "$#" -eq 1 && test -f "$1" || exit 1
	artifact=$1
}

reject_package() {
	output="$format-$1"
	shift
	run 1 dotnet "$packager" "$format" --source:. "--output:$output" --name:example --version:1.0.0 \
		--platform:Linux "--architecture:$arch" --install-path:/opt/zongsoft/server "$@"
	test ! -d "$output"
	printf '%s OK\n' "$output"
}

plan() {
	name="$format-$1"
	expected_code=$2
	shift 2
	printf '%s\n' name=demo version=1.0.0 source=. "architecture=$arch" "output=$name-plan" \
		'[api]' "package=$artifact" "$@" >input.container
	run "$expected_code" dotnet "$containerizer" plan input.container
	if [ "$expected_code" -eq 0 ]; then
		set -- "$name-plan"/*.container
		test "$#" -eq 1 && test -f "$1" || exit 1
		run 0 dotnet "$containerizer" plan "$1" "--output:$name-replay"
	else
		set -- "$name-plan"/*.container
		test ! -e "$1"
	fi
	printf '%s OK\n' "$name"
}

check_setting() {
	for stage in plan replay; do
		grep -Fqx -e "$2" -e "$2$(printf '\r')" "$format-$1-$stage"/*.container
	done
}

for format in tar deb rpm; do
	extension=$format
	if [ "$format" = tar ]; then extension=tar.gz; fi

	assembly=app.dll
	if [ "$format" = rpm ]; then assembly=app.DLL; fi
	package dotnet --runtime:NeT "example.dll:bin/$assembly" example.runtimeconfig.json:bin/app.runtimeconfig.json
	plan dotnet 0 runtime=dotnet
	check_setting dotnet 'runtime=dotnet'

	reject_package dev --daemon-directory:bin '--daemon-command:dotnet app.dll' --runtime:dotnet example.dll:bin/app.dll \
		example.runtimeconfig.json:bin/app.runtimeconfig.json dev.json:bin/app.runtimeconfig.dev.json
	grep -Fq 'app.runtimeconfig.dev.json' command.log
	package external-dev '--daemon-command:dotnet app.dll' example.dll:bin/app.dll \
		example.runtimeconfig.json:bin/app.runtimeconfig.json dev.json:bin/app.runtimeconfig.dev.json
	plan implicit-dev 2 runtime=dotnet
	grep -Fq 'app.runtimeconfig.dev.json' command.log
	plan external-dev 0 runtime=provided
	plan external-dev-mount 2 runtime=provided 'file!bin/app.runtimeconfig.dev.json=helper.js'
	reject_package mixed --daemon-directory:bin '--daemon-command:dotnet app.dll' --runtime:dotnet example.dll:bin/app.dll mixed.json:bin/app.runtimeconfig.json

	package policy --daemon:policy.service --runtime:dotnet example.dll:bin/app.dll example.runtimeconfig.json:bin/app.runtimeconfig.json
	plan policy-invalid 2 runtime=dotnet
	grep -Fq 'DOTNET_ROLL_FORWARD' command.log
	plan policy-override 0 runtime=dotnet 'environment!DOTNET_ROLL_FORWARD=Disable'

	package aspnet --runtime:AspNet@10.0 "example.dll:bin/$assembly" web.runtimeconfig.json:bin/app.runtimeconfig.json
	plan aspnet 0 runtime=ASPNETCORE
	check_setting aspnet 'runtime=aspnetcore'

	package dotnet-exec --runtime:dotnet "--daemon-command:dotnet exec ./$assembly --info --runtimeconfig other.json helper.dll" \
		"example.dll:bin/$assembly" example.runtimeconfig.json:bin/app.runtimeconfig.json
	plan dotnet-exec 0 runtime=dotnet
	plan dotnet-exec-version 2 runtime=dotnet@99.0
	plan dotnet-exec-mount 2 runtime=dotnet "file!bin/$assembly=helper.js"

	run 1 dotnet "$packager" "$format" --source:. "--output:$format-incomplete" --name:example --version:1.0.0 \
		--platform:Linux "--architecture:$arch" --install-path:/opt/zongsoft/server --daemon:apphost.service --runtime:dotnet \
		regular/worker:bin/launcher regular/worker.runtimeconfig.json:bin/worker.runtimeconfig.json example.dll:bin/launcher.dll
	grep -Fq '/opt/zongsoft/server/bin/worker.dll' command.log
	test ! -d "$format-incomplete"
	printf '%s OK\n' "$format-incomplete"

	package apphost --daemon:apphost.service --runtime:dotnet regular/worker:bin/launcher \
		regular/worker.dll:bin/worker.dll regular/worker.runtimeconfig.json:bin/worker.runtimeconfig.json
	plan apphost 0 runtime=dotnet
	printf '%s\n' 'app_path=/opt/zongsoft/server/bin:/usr/bin' >.env
	plan apphost-path 0 runtime=dotnet 'environment!PATH=${app_path}'
	check_setting apphost-path 'environment!PATH=${app_path}'
	: >.env
	plan apphost-missing-runtime 2
	plan apphost-mount 2 runtime=dotnet 'file!bin/worker.dll=helper.js'
	plan apphost-config 2 runtime=dotnet 'file!bin/worker.runtimeconfig.json=helper.js'

	package renamed --runtime:provided '--daemon-command:./node' regular/worker:bin/node regular/worker.dll:bin/worker.dll
	plan renamed 0 runtime=provided
	plan renamed-mount 2 runtime=provided 'file!bin/worker.dll=helper.js'
	package single --daemon:apphost.service --runtime:provided single/worker:bin/launcher
	plan single 0 runtime=provided

	package node --daemon:worker@east --runtime:node@22 '--libraries:CPP;openssl@3' helper.service \
		'--daemon-command:node --require ./helper.js server.mjs' helper.js:bin/helper.js server.mjs:bin/server.mjs
	plan node 0 runtime=NODE 'libraries=libgcc;StDc++;openssl;cpp'
	check_setting node 'runtime=nodejs'
	check_setting node 'libraries=libgcc;libstdc++;openssl@3'
	plan node-version 2 runtime=node@24
	plan node-abi 2 runtime=node 'libraries=openssl@1.1'
	plan node-required 2
	plan node-provided 2 runtime=provided
	plan document-mount 2 runtime=node 'file!.application=helper.js'
	plan node-mount 2 runtime=node 'file!bin/server.mjs=helper.js'

	package node-directory '--daemon-command:node node/server.mjs' server.mjs:bin/node/server.mjs
	plan node-directory 0 runtime=node 'file!bin/node/settings.json=helper.js'
	plan node-directory-shadow 0 runtime=provided 'environment!PATH=.:/usr/bin' 'file!bin/node/settings.json=helper.js'

	package shadow '--daemon-command:node server.mjs' server.mjs:bin/server.mjs regular/worker:tools/node
	plan deferred-node 0 runtime=node 'environment!PATH=${choice}'
	check_setting deferred-node 'environment!PATH=${choice}'
	plan deferred-node-mount 2 runtime=node 'environment!PATH=${choice}' 'file!bin/server.mjs=helper.js'

	reject_package missing --daemon-directory:bin '--daemon-command:node --require ./helper.js missing.mjs' helper.js:bin/helper.js
	grep -Fq '/opt/zongsoft/server/bin/missing.mjs' command.log

	reject_package missing-jar --daemon-directory:bin '--daemon-command:java -jar missing.jar' api.jar:missing.jar helper.js:bin/helper.js
	grep -Fq '/opt/zongsoft/server/bin/missing.jar' command.log
	reject_package missing-provided --daemon-directory:bin --runtime:provided '--daemon-command:java -jar missing.jar' helper.js:bin/helper.js
	grep -Fq '/opt/zongsoft/server/bin/missing.jar' command.log

	reject_package missing-python --daemon-directory:bin '--daemon-command:python3 -u missing.py' main.py:bin/main.py
	grep -Fq '/opt/zongsoft/server/bin/missing.py' command.log

	reject_package missing-dll --daemon-directory:bin '--daemon-command:dotnet exec missing.dll' example.runtimeconfig.json:bin/missing.runtimeconfig.json
	grep -Fq '/opt/zongsoft/server/bin/missing.dll' command.log
	reject_package missing-existing --runtime:provided --daemon:missing.service example.dll:bin/app.dll
	grep -Fq '/opt/zongsoft/server/bin/missing.dll' command.log
	reject_package template --daemon:worker@ --daemon-command:./worker program:worker
	reject_package continued --daemon:continued.service program:bin/worker
	reject_package alias --runtime:dotnet --daemon-command:./node script:node example.dll:node.dll example.runtimeconfig.json:node.runtimeconfig.json

	package script-sidecar --daemon-command:./worker script:bin/worker example.runtimeconfig.json:bin/worker.runtimeconfig.json
	plan script-sidecar 0
	plan script-sidecar-provided 0 runtime=provided
	plan script-sidecar-framework 2 runtime=dotnet

	package env-worker --daemon-command:./worker env-worker:bin/worker
	plan env-worker 0 runtime=provided 'file!bin/settings=helper.js'
	plan env-worker-interpreter 2 runtime=provided 'environment!PATH=/opt/tools:/usr/bin' 'file!/opt/tools/python3=helper.js'
	grep -Fq '/opt/tools/python3' command.log

	package python-module '--daemon-command:python3 -m app.worker' helper.js:bin/helper.js
	plan python-module 0 runtime=python
	plan python-bytecode 2 runtime=provided 'file!bin/app/worker.pyc=helper.js'
	plan python-site 2 runtime=python@3.13 'file!/opt/python/lib/python3.13/site-packages/app/__init__.py=helper.js'
	plan python-dynload 2 runtime=python@3.13 'file!/opt/python/lib/python3.13/lib-dynload/app/worker.pyc=helper.js'
	grep -Fq '/lib-dynload/app/worker.pyc' command.log
	plan python-shadow 2 runtime=python@3.13 'file!bin/app/worker.so=helper.js'
	grep -Fq 'worker.so' command.log
	plan python-stdlib-archive 2 runtime=python@3.13 'file!/opt/python/lib/python313.zip=helper.js'
	grep -Fq '/opt/python/lib/python313.zip' command.log
	plan python-missing-paths 0 runtime=python 'environment!PYTHONPATH=${module_path}' 'environment!PYTHONSAFEPATH=${safe_path}'
	grep -Fq 'environment!PYTHONPATH' command.log
	grep -Fq 'environment!PYTHONSAFEPATH' command.log
	check_setting python-missing-paths 'environment!PYTHONPATH=${module_path}'
	check_setting python-missing-paths 'environment!PYTHONSAFEPATH=${safe_path}'
	printf '%s\n' 'vendor=/opt/zongsoft/server/vendor' >.env
	plan python-env 2 runtime=python 'environment!PYTHONPATH=${vendor}' 'file!vendor/app/worker.py=helper.js'
	grep -Fq '/vendor/app/worker.py' command.log
	: >.env
	package normalized --daemon:normalized.service --runtime:python main.py:bin/main.py
	plan normalized 0 runtime=python
	reject_package root '--daemon-command:/opt/zongsoft/server' main.py:bin/main.py
	reject_package trailing --runtime:provided '--daemon-command:java -jar api.jar/.' api.jar:api.jar

	package auxiliary --daemon:backend@one.service --runtime:py main.py:bin/main.py \
		empty.txt:templates/.application payload.bin:templates/other.service
	plan auxiliary 0 runtime=python3 'file!templates/other.service=helper.js'

	package existing --daemon:backend@one.service --runtime:py helper.service main.py:bin/main.py
	plan existing 0 runtime=PYTHON3
	check_setting existing 'runtime=python'

	package static-bom --daemon:static-bom.service --runtime:py main.py:bin/main.py
	plan static-bom 0 runtime=python3
	package dynamic-bom --daemon:dynamic-bom.service --runtime:py main.py:bin/main.py
	plan dynamic-bom 2 runtime=python3
	grep -q 'DynamicUser' command.log

	package file-env --daemon:file-env.service --runtime:py main.py:bin/main.py
	plan file-env 2 runtime=python3
	grep -Fq 'EnvironmentFile' command.log
	grep -Fq 'file-env.service' command.log

	package invalid-env --daemon:invalid-env.service --runtime:py main.py:bin/main.py
	plan invalid-env 2 runtime=python3
	grep -q 'Environment' command.log

	package generated-env --runtime:py '--daemon-command:python3 -u main.py' --daemon-environments:LABEL \
		'--LABEL:two words PATH=/missing' main.py:bin/main.py
	plan generated-env 0 runtime=python3

	package provided-hash --runtime:provided '--daemon-command:python --check-hash-based-pycs always main.py' main.py:bin/main.py
	plan provided-hash 0 runtime=provided 'file!bin/settings.json=helper.js'
	plan provided-hash-mount 2 runtime=provided 'file!bin/main.py=helper.js'

	package provided-python --runtime:provided '--daemon-command:python manage --config settings.json' main.py:bin/manage
	plan provided-python 0 runtime=provided 'file!bin/settings.json=helper.js'
	plan provided-python-mount 2 runtime=provided 'file!./bin/manage=helper.js'

	package provided-java --runtime:provided '--daemon-command:java -jar worker --config settings.json' api.jar:bin/worker
	plan provided-java 0 runtime=provided 'file!bin/settings.json=helper.js'
	plan provided-java-mount 2 runtime=provided 'file!/opt/zongsoft/server/bin/worker=helper.js'

	package provided-node --runtime:provided '--daemon-command:node --require ./helper.js -- worker' helper.js:bin/helper.js server.mjs:bin/worker
	plan provided-node 0 runtime=provided 'file!bin/settings.json=helper.js'
	plan provided-node-mount 2 runtime=provided 'file!bin/worker=helper.js'

	run 1 dotnet "$packager" "$format" --source:. "--output:$format-java-class" --name:example --version:1.0.0 \
		--platform:Linux "--architecture:$arch" --install-path:/opt/zongsoft/server --daemon:main.service --runtime:java api.jar:bin/api.jar
	grep -Fq -- '-jar' command.log
	test ! -d "$format-java-class"
	printf '%s OK\n' "$format-java-class"

	package java-unconstrained --daemon:main.service api.jar:bin/api.jar
	plan java-class-runtime 2 runtime=java
	grep -Fq -- '-jar' command.log
	plan java-class-mount 2 runtime=provided 'file!bin/settings.json=helper.js'
	grep -Fq 'file!' command.log

	package java --runtime:jre@17 '--daemon-command:java -Xmx256m --add-opens java.base/java.lang=ALL-UNNAMED -jar ./api.jar -jar settings.jar' api.jar:bin/api.jar
	plan java 0 runtime=JRE 'file!bin/settings.jar=helper.js'
	check_setting java 'runtime=java'
	plan java-mount 2 runtime=java 'file!bin/api.jar=helper.js'
	plan java-version 2 runtime=java@21
	plan invalid-path 2 runtime=java 'environment!PATH=/nonexistent'

	package java8 --runtime:java@8 '--daemon-command:java -jar api.jar' api.jar:bin/api.jar
	plan java8 0 runtime=jre@8
	check_setting java8 'runtime=java@8'
	plan java8-default 0 runtime=java
	plan java8-conflict 2 runtime=java@17

	package exact --runtime:java@21.0.13.1 '--daemon-command:java -jar api.jar' api.jar:bin/api.jar
	plan exact-line 0 runtime=java@21.0
	plan exact-short 2 runtime=java@21.0.13
	package short --runtime:java@21.0.13 '--daemon-command:java -jar api.jar' api.jar:bin/api.jar
	plan exact-long 2 runtime=java@21.0.13.1

	run 1 dotnet "$packager" "$format" --source:. "--output:$format-wrong" --name:example --version:1.0.0 \
		--platform:Linux "--architecture:$other" --daemon-command:./program program
	grep -q 'ELF' command.log
	test ! -d "$format-wrong"
	printf '%s OK\n' "$format-architecture"

	run 1 dotnet "$packager" "$format" --source:. "--output:$format-relative" --name:example --version:1.0.0 \
		--platform:Linux "--architecture:$arch" --install-path:/opt/zongsoft/server --daemon:relative.service program:bin/publish
	grep -Fq 'ExecStart' command.log
	grep -Fq './publish' command.log
	test ! -d "$format-relative"
	printf '%s OK\n' "$format-relative"

	package native --daemon-command:./publish program:bin/publish
	plan native 0
	package script --daemon-command:./launch script:bin/launch
	plan script 0
	reject_package invalid --daemon-directory:bin --daemon-command:./program invalid:bin/program
	reject_package crlf --daemon-directory:bin --daemon-command:./program crlf:bin/program
	package oneshot --daemon:oneshot.service script:bin/launch
	plan oneshot 2
	grep -Fq 'Type=oneshot' command.log
done
