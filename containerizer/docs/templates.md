[English](templates.md) | [简体中文](templates.zh-Hans.md)

# Service template reference

See the [README](../README.md#built-in-services) for everyday settings. This reference covers repositories, ports, parameter mappings and custom template syntax. Built-ins live in [templates](../templates), consumed by [TemplateCatalog](../src/TemplateCatalog.cs), [ServiceOptions](../src/ServiceOptions.cs) and [ServiceImagePreparer](../src/ServiceImagePreparer.cs). Declarations do not establish actual runtime acceptance for every image tag/platform combination.

## Built-in repositories and storage

Put the repository in `image` and the default image tag in a separate root field, `tag`. Explicit component tags and project defaults take precedence. See [service defaults and variables](../README.md#service-defaults-and-variables).

Data paths below are inside containers. Host persistent directories use `/var/lib/containerizer/data/<name>/<service>/`, adding stable mount IDs when there are multiple data mounts.

| Service | Default repository | Declared architectures | Container data paths |
| --- | --- | --- | --- |
| `caddy` | `docker.io/library/caddy` | `x64;arm64` | `/data` |
| `canal-server` | `docker.io/canal/canal-server` | `x64;arm64` | `/home/admin/canal-server/data` |
| `clickhouse` | `docker.io/clickhouse/clickhouse-server` | `x64;arm64` | `/var/lib/clickhouse` |
| `consul` | `docker.io/hashicorp/consul` | `x64;arm64` | `/consul/data` |
| `consul-client` | `docker.io/hashicorp/consul` | `x64;arm64` | `/consul/data` |
| `consul-server` | `docker.io/hashicorp/consul` | `x64;arm64` | `/consul/data` |
| `elasticsearch` | `docker.elastic.co/elasticsearch/elasticsearch` | `x64;arm64` | `/usr/share/elasticsearch/data` |
| `emqx` | `docker.io/emqx/emqx` | `x64;arm64` | `/opt/emqx/data` |
| `etcd` | `quay.io/coreos/etcd` | `x64;arm64` | `/etcd-data` |
| `filebeat` | `docker.elastic.co/beats/filebeat` | `x64;arm64` | `/usr/share/filebeat/data` |
| `grafana` | `docker.io/grafana/grafana` | `x64;arm64` | `/var/lib/grafana` |
| `haproxy` | `docker.io/library/haproxy` | `x64;arm64` | — |
| `influxdb` | `docker.io/library/influxdb` | `x64;arm64` | `/var/lib/influxdb2` |
| `kafka` | `docker.io/apache/kafka` | `x64;arm64` | `/var/lib/kafka/data` |
| `kibana` | `docker.elastic.co/kibana/kibana` | `x64;arm64` | `/usr/share/kibana/data` |
| `logstash` | `docker.elastic.co/logstash/logstash` | `x64;arm64` | `/usr/share/logstash/data` |
| `loki` | `docker.io/grafana/loki` | `x64;arm64` | `/loki` |
| `mariadb` | `docker.io/library/mariadb` | `x64;arm64` | `/var/lib/mysql` |
| `memcached` | `docker.io/library/memcached` | `x64;arm64` | — |
| `mongodb` | `docker.io/library/mongo` | `x64;arm64` | `/data/db` |
| `mosquitto` | `docker.io/library/eclipse-mosquitto` | `x64;arm64` | `/mosquitto/data` |
| `mysql` | `docker.io/library/mysql` | `x64;arm64` | `/var/lib/mysql` |
| `nacos` | `docker.io/nacos/nacos-server` | `x64;arm64` | `/home/nacos/data` |
| `nats` | `docker.io/library/nats` | `x64;arm64` | `/data` |
| `nginx` | `docker.io/library/nginx` | `x64;arm64` | — |
| `opensearch` | `docker.io/opensearchproject/opensearch` | `x64;arm64` | `/usr/share/opensearch/data` |
| `otel` | `docker.io/otel/opentelemetry-collector-contrib` | `x64;arm64` | — |
| `postgresql` | `docker.io/library/postgres` | `x64;arm64` | `/var/lib/postgresql` |
| `prometheus` | `docker.io/prom/prometheus` | `x64;arm64` | `/prometheus` |
| `rabbitmq` | `docker.io/library/rabbitmq` | `x64;arm64` | `/var/lib/rabbitmq` |
| `redis` | `docker.io/library/redis` | `x64;arm64` | `/data` |
| `rocketmq-broker` | `docker.io/apache/rocketmq` | `x64;arm64` | `/home/rocketmq/store` |
| `rocketmq-dashboard` | `docker.io/apacherocketmq/rocketmq-dashboard` | `x64;arm64` | — |
| `rocketmq-namesrv` | `docker.io/apache/rocketmq` | `x64;arm64` | — |
| `rustfs` | `docker.io/rustfs/rustfs` | `x64;arm64` | `/data` |
| `sqlserver` | `mcr.microsoft.com/mssql/server` | `x64` | `/var/opt/mssql` |
| `tdengine` | `docker.io/tdengine/tsdb` | `x64;arm64` | `/var/lib/taos` |
| `valkey` | `docker.io/valkey/valkey` | `x64;arm64` | `/data` |
| `xxl-job-admin` | `docker.io/xuxueli/xxl-job-admin` | `x64` | `/data/applogs` |
| `zipkin` | `docker.io/openzipkin/zipkin` | `x64;arm64` | — |
| `zookeeper` | `docker.io/library/zookeeper` | `x64;arm64` | `/data` |

Nginx plans ingress from application hosting assets. Caddy/haproxy use their own templates and do not read nginx .bindings. Applications themselves do not use infrastructure templates.

## Parameter mappings

These are all template-declared environment/command parameters. Unset optional parameters are omitted, leaving image behavior intact. Explicit empty values are retained; make rejects empty required values. Values are strings; images enforce password policies, units and combinations. Only the variable-binding column establishes automatic .env bindings.

| Service | Parameter | Environment variable or argument | Default | Variable binding | Requirement |
| --- | --- | --- | --- | --- | --- |
| `canal-server` | `mysql` | `canal.instance.master.address` | `mysql` | — | Required service reference |
| `canal-server` | `destination` | `canal.destinations` | `example` | — | Required |
| `canal-server` | `user` | `canal.instance.dbUsername` | `canal` | — | Required |
| `canal-server` | `password` | `canal.instance.dbPassword` | — | — | Required |
| `canal-server` | `server-id` | `canal.instance.mysql.slaveId` | — | — | Optional |
| `canal-server` | `filter` | `canal.instance.filter.regex` | — | — | Optional |
| `canal-server` | `exclude` | `canal.instance.filter.black.regex` | — | — | Optional |
| `consul-client` | `server` | `-retry-join` | `consul-server` | — | Required service reference |
| `consul-client`, `consul-server` | `datacenter` | `-datacenter` | `dc1` | — | Required |
| `consul-client`, `consul-server` | `node` | `-node` | Container hostname | — | Optional |
| `elasticsearch` | `password` | `ELASTIC_PASSWORD` | — | — | Required |
| `filebeat` | `logstash` | `LOGSTASH_HOST` | `logstash` | — | Reference for the bundled configuration |
| `filebeat` | `elasticsearch` | `ES_HOSTS` | — | — | Reference for direct output |
| `filebeat` | `path` | `LOG_PATH` | `/logs/*.log` | — | Required |
| `grafana` | `admin-password` | `GF_SECURITY_ADMIN_PASSWORD` | — | — | Required |
| `kibana` | `elasticsearch` | `ELASTICSEARCH_HOSTS` | `elasticsearch` | — | Required service reference |
| `kibana` | `user` | `ELASTICSEARCH_USERNAME` | `kibana_system` | — | Required |
| `kibana` | `password` | `ELASTICSEARCH_PASSWORD` | — | — | Required |
| `kibana` | `language` | `I18N_LOCALE` | `en` | — | Optional |
| `logstash` | `elasticsearch` | `ES_HOSTS` | `elasticsearch` | — | Required service reference |
| `logstash` | `user` | `ES_USER` | — | — | Required |
| `logstash` | `password` | `ES_PASSWORD` | — | — | Required |
| `mariadb` | `root-password` | `MARIADB_ROOT_PASSWORD` | — | — | Required |
| `mariadb` | `database` | `MARIADB_DATABASE` | — | — | Optional |
| `mariadb` | `user` | `MARIADB_USER` | — | — | Optional |
| `mariadb` | `password` | `MARIADB_PASSWORD` | — | — | Optional |
| `mongodb` | `root-user` | `MONGO_INITDB_ROOT_USERNAME` | — | — | Required |
| `mongodb` | `root-password` | `MONGO_INITDB_ROOT_PASSWORD` | — | — | Required |
| `mysql` | `root-password` | `MYSQL_ROOT_PASSWORD` | — | `mysql:root_password` | Required |
| `mysql` | `database` | `MYSQL_DATABASE` | — | — | Optional |
| `mysql` | `user` | `MYSQL_USER` | — | — | Optional |
| `mysql` | `password` | `MYSQL_PASSWORD` | — | — | Optional |
| `nacos` | `mode` | `MODE` | `standalone` | — | Optional |
| `nacos` | `auth-token` | `NACOS_AUTH_TOKEN` | — | — | Required |
| `nacos` | `identity-key` | `NACOS_AUTH_IDENTITY_KEY` | — | — | Required |
| `nacos` | `identity-value` | `NACOS_AUTH_IDENTITY_VALUE` | — | — | Required |
| `opensearch` | `password` | `OPENSEARCH_INITIAL_ADMIN_PASSWORD` | — | — | Required |
| `postgresql` | `password` | `POSTGRES_PASSWORD` | — | — | Required |
| `postgresql` | `user` | `POSTGRES_USER` | `postgres` | — | Optional |
| `postgresql` | `database` | `POSTGRES_DB` | `postgres` | — | Optional |
| `rabbitmq` | `user` | `RABBITMQ_DEFAULT_USER` | — | — | Required |
| `rabbitmq` | `password` | `RABBITMQ_DEFAULT_PASS` | — | — | Required |
| `redis` | `maxmemory` | `--maxmemory` | — | — | Optional |
| `redis` | `maxmemory-policy` | `--maxmemory-policy` | — | — | Optional |
| `rocketmq-broker` | `namesrv` | `NAMESRV_ADDR` | `rocketmq-namesrv` | — | Required service reference |
| `rocketmq-dashboard` | `namesrv` | `ROCKETMQ_CONFIG_NAMESRVADDRS` | `rocketmq-namesrv` | — | Required service reference |
| `rocketmq-dashboard` | `proxy` | `ROCKETMQ_CONFIG_PROXYADDRS` | `rocketmq-broker` | — | Optional service reference |
| `rustfs` | `access-key` | `RUSTFS_ACCESS_KEY` | — | `rustfs:access_key` | Required |
| `rustfs` | `secret-key` | `RUSTFS_SECRET_KEY` | — | `rustfs:secret_key` | Required |
| `sqlserver` | `password` | `MSSQL_SA_PASSWORD` | — | — | Required |
| `sqlserver` | `accept-eula` | `ACCEPT_EULA` | — | — | Required |
| `valkey` | `maxmemory` | `--maxmemory` | — | — | Optional |
| `valkey` | `maxmemory-policy` | `--maxmemory-policy` | — | — | Optional |
| `xxl-job-admin` | `mysql` | `SPRING_DATASOURCE_URL` | `mysql` | — | Required service reference |
| `xxl-job-admin` | `database` | Used in JDBC URL | `xxl_job` | — | Required |
| `xxl-job-admin` | `user` | `SPRING_DATASOURCE_USERNAME` | — | — | Required |
| `xxl-job-admin` | `password` | `SPRING_DATASOURCE_PASSWORD` | — | — | Required |
| `xxl-job-admin` | `language` | `XXL_JOB_I18N` | `zh_CN` | — | Optional |
| `xxl-job-admin` | `retention` | `XXL_JOB_LOGRETENTIONDAYS` | `30` | — | Optional |
| `zipkin` | `sampling` | `COLLECTOR_SAMPLE_RATE` | `1.0` | — | Optional |

Common parameters and dedicated transformations:

| Parameter | Meaning |
| --- | --- |
| port | Default publication; except nginx, accepts an integer, IPv4:port, [IPv6]:port or none |
| storage | Available with writable data directories. Defaults to persistent. Only private storage can be temporary. A writer sharing any directory must use persistent storage |
| Redis/Valkey persistence | both (default), rdb, aof or none; RDB schedule is `3600 1 300 100 60 10000` and AOF uses everysec |
| Redis/Valkey password | Empty/no authentication by default; a nonempty value sets requirepass and matching authenticated health checks |
| nginx port | Comma-separated original-listener-port:host-port pairs, such as `80:18080,443:none`; unspecified ports keep their original number |

Persistence none disables automatic snapshots/AOF without deleting old files or prohibiting manual saves. Password provides simple authentication, without generating multi-user ACL configuration. Maxmemory/policy use the chosen image's syntax. Operators set SQL Server accept-eula according to its license. Database initialization parameters do not automatically update credentials in existing data.

Auxiliary publications do not activate features absent from the selected image:

| Service | Parameter | Container port | Default host publication |
| --- | --- | --- | --- |
| `canal-server` | `metrics-port` | `11112` | `none` |
| `clickhouse` | `native-port` | `9000` | `none` |
| `emqx` | `dashboard-port` | `18083` | `none` |
| `emqx` | `websocket-port` | `8083` | `none` |
| `logstash` | `api-port` | `9600` | `none` |
| `nacos` | `console-port` | `8080` | `none` |
| `nacos` | `grpc-port` | `9848` | `none` |
| `nats` | `monitoring-port` | `8222` | `none` |
| `otel` | `http-port` | `4318` | `none` |
| `rabbitmq` | `management-port` | `15672` | `none` |
| `rocketmq-broker` | `remoting-port` | `8080` | `none` |
| `rocketmq-broker` | `grpc-port` | `8081` | `none` |
| `rustfs` | `console-port` | `9001` | `127.0.0.1:9001` |
| `tdengine` | `console-port` | `6060` | `127.0.0.1:6060` |

RabbitMQ management requires an image with management enabled. Nacos console ports depend on the corresponding image layout; operators still configure client gRPC port offsets. TDengine 6041 carries both REST and `/rest/ws`; its 6060 console requires an image that includes and starts Explorer. RustFS's console uses `/rustfs/console/`, while the root may return an S3 response. Automatic port avoidance does not rewrite client configuration.

### Consul

`consul-server` bootstraps a single-server cluster. The `server` setting on `consul-client` references that service. Both roles use the same official image tag by default and mount separate data directories at `/consul/data`. A single server provides no high availability.

```ini
[registry]
template=consul-server
settings=port=none;datacenter=stage;node=server01

[consul-agent]
template=consul-client
settings=server=registry;datacenter=stage;node=agent01
```

Set `server` to the service name. Containerizer generates `-retry-join registry` for the Client and starts it after the Server passes its health check. Changing the Server’s host port to `18500` leaves the join target at `registry`. Applications connect to `consul-agent:8500`. Set `port=none` on the Client as well for container-only access.

After a Server restart, the Client may take time to rediscover a changed address. Wait for `consul catalog nodes` on the Client to succeed before resuming requests.

Use the same `datacenter` for both roles and a unique `node` name per agent. Consul defaults to the container hostname, which can change on recreation. Set `node` explicitly for a stable name. With multiple Clients, use distinct host ports or disable publication.

`consul` runs `agent -dev` for standalone development and cannot serve as a `server` reference. To keep an existing `[consul]` section name while switching to a persistent Server, set `template=consul-server` there and `settings=server=consul` on the Client. In-memory development data does not migrate automatically.

### RocketMQ

Use one NameServer and one Broker with the embedded Proxy. Both templates select the same official image tag by default. If you override it, choose compatible tags for both roles.

Set `namesrv` to the name of a service that uses `rocketmq-namesrv`. Omit the port. This example publishes only the Proxy’s gRPC port on the host.

```ini
[queue]
template=rocketmq-broker
settings=namesrv=registry;port=none;grpc-port=18081

[registry]
template=rocketmq-namesrv
settings=port=none
```

Containerizer sets `NAMESRV_ADDR=registry:9876` for `queue` and starts it after `registry` passes its health check. Changing the NameServer setting to `port=19876` leaves that internal address unchanged. The NameServer check connects to port 9876. The Broker check connects to port 10911 and the embedded Proxy’s Remoting (8080) and gRPC (8081) ports. On each startup it also waits for the NameServer to list this Broker. Neither check sends messages.

Connect a gRPC client to `queue:8081` inside the network or to `127.0.0.1:18081` on the host. Clients that query the NameServer directly must also be able to reach the Broker address it returns. Publishing host ports does not rewrite that address.

#### RocketMQ Dashboard

Add the following section to the example above to run Dashboard on the container network at `console:9191`.

```ini
[console]
template=rocketmq-dashboard
settings=namesrv=registry;proxy=queue;port=none
environment!SERVER_PORT=9191
```

Dashboard waits for both services. It uses `registry:9876` for the NameServer and `queue:8080` for the Proxy’s Remoting endpoint. Set `proxy` to the Broker service name. Neither `remoting-port` nor `grpc-port` needs to be published for Dashboard. An explicit `proxy=` clears the default Proxy reference and its startup dependency. The console can still display the image’s local Proxy address.

The HTTP check uses `SERVER_PORT`, which defaults to 8082. Override it only for container-only access with `port=none`. To access Dashboard on host port 9191 while retaining the default container port, omit `environment!SERVER_PORT` and use `settings=namesrv=registry;proxy=queue;port=9191`.

### Canal and XXL-JOB

This manifest fragment uses one migration to prepare the replication account and scheduler tables. Both clients wait for MySQL to reach `initialized` by default. For a database initialized externally, omit the migration and set `dependencies=store:healthy` on both clients.

```ini
migration#1=./jobs(migrate)@1.0_linux-x64.tar.gz
migration#1.dependencies=store:healthy
migration#1.provides=store:initialized

[store]
template=mysql
settings=root-password=${mysql:root_password};port=none

[canal-server]
settings=mysql=store;user=reader;password=${canal:password};destination=orders;server-id=33061

[xxl-job-admin]
settings=mysql=store;user=jobs;password=${jobs:password};database=xxl_job;port=35888
```

- Canal Server connects to MySQL on its container port. Enable binary logging, preferably with `ROW` and `FULL` row images. Grant the replication account read access to the selected databases and the necessary replication privileges. Assign a distinct `server-id` to each subscriber. Use `destination` for a single instance and `filter` and `exclude` for Canal table name patterns. The persistent directory stores offsets and schema history. Subscribers connect to `canal-server:11111`. Metrics are at `http://canal-server:11112/metrics`. The health check verifies the listener and instance metrics. Confirm replication progress separately using binlog metrics or a consumer.
- Initialize XXL-JOB Admin with `doc/db/tables_xxl_job.sql` from the [release](https://github.com/xuxueli/xxl-job/releases) matching the image. The template connects to an existing database. Change the initial administrator credentials and set communication tokens on the executor groups. The example publishes the console at `http://127.0.0.1:35888/xxl-job-admin/` and keeps container port `8080`. The default image supports x64 only.

### Elastic log collection

Elasticsearch, Kibana, Logstash and Filebeat use matching default versions. Check them together when overriding tags. The following fragment assumes a manifest with a Web application and managed nginx. Supply a server certificate covering the Elasticsearch service name, its private key and the issuing CA. If you rename the service, update the certificate and reference parameters. Protect the completed manifest and archive as sensitive files.

```ini
[elasticsearch]
settings=password=${search:password};port=none
environment!ES_SETTING_DISCOVERY_TYPE=single-node
environment!ES_SETTING_XPACK_SECURITY_AUTOCONFIGURATION_ENABLED=false
environment!ES_SETTING_XPACK_SECURITY_ENABLED=true
environment!ES_SETTING_XPACK_SECURITY_HTTP_SSL_ENABLED=true
environment!ES_SETTING_XPACK_SECURITY_HTTP_SSL_CERTIFICATE=elasticsearch.crt
environment!ES_SETTING_XPACK_SECURITY_HTTP_SSL_KEY=elasticsearch.key
file!/usr/share/elasticsearch/config/elasticsearch.crt=./tls/elasticsearch.crt
file!/usr/share/elasticsearch/config/elasticsearch.key=./tls/elasticsearch.key

[kibana]
settings=password=${kibana:password};language=zh-CN
environment!ELASTICSEARCH_SSL_CERTIFICATEAUTHORITIES=/usr/share/kibana/config/ca.crt
file!/usr/share/kibana/config/ca.crt=./tls/ca.crt

[logstash]
settings=user=writer;password=${logs:password};port=none
file!/usr/share/logstash/config/ca.crt=./tls/ca.crt

[filebeat]
data!/logs=nginx:access

[nginx]
data!/var/log/site=access
```

1. Set the `kibana_system` password in Elasticsearch and create a Logstash user that can write to `logs-*`. The example uses cluster `monitor` and index privileges for writing, creating and managing the target indices. The credentials in `settings` authenticate the clients. Provision the accounts separately. A [migration](../README.md#migrations) can provide `elasticsearch:initialized` on a fresh installation. Set `dependencies=elasticsearch:initialized` on both Kibana and Logstash in that case.
2. Configure nginx in the application to write `/var/log/site/access.log`. Grant the Filebeat user directory traversal and file read access. Filebeat reads `/logs/*.log`, stores its own offsets and forwards to `logstash:5044`. Small files may need to grow to the default fingerprint length before collection begins.
3. The built-in [pipeline](../templates/elastic/logstash.conf) verifies the Elasticsearch HTTPS certificate using the CA file shown above and writes daily indices matching `logs-*`. Create a data view in Kibana at `http://127.0.0.1:5601`. The Beats input is for the internal network. The example disables host publication.
4. To replace the pipeline, set `file!/usr/share/logstash/pipeline/logstash.conf=./pipeline.conf`. Similarly, use `file!/usr/share/filebeat/filebeat.yml=./filebeat.yml` to replace the [bundled configuration](../templates/elastic/filebeat.yml). Files are copied verbatim. The images resolve variables inside them. Custom configurations must preserve the listeners and monitoring endpoints used by the health checks.

#### Direct Filebeat output to Elasticsearch

If your logs need no processing, omit `[logstash]` and replace the previous `[filebeat]` component with the following fragment. Clearing `logstash` removes its default reference and startup dependency. Supply an Elasticsearch output configuration at the same time and grant the writer the corresponding permissions on `direct-*` indices.

```ini
[filebeat]
settings=logstash=;elasticsearch=elasticsearch
data!/logs=nginx:access
environment!ES_USER=writer
environment!ES_PASSWORD=${logs:password}
file!/usr/share/filebeat/ca.crt=./tls/ca.crt
file!/usr/share/filebeat/filebeat.yml=./direct.yml
```

Save the following as `direct.yml`. If a migration creates the account, add `dependencies=elasticsearch:initialized` to Filebeat.

```yaml
filebeat.inputs:
  - type: filestream
    id: shared-logs
    paths: ["${LOG_PATH}"]

output.elasticsearch:
  hosts: ["${ES_HOSTS}"]
  username: "${ES_USER}"
  password: "${ES_PASSWORD}"
  ssl.certificate_authorities: ["/usr/share/filebeat/ca.crt"]
  index: "direct-%{+yyyy.MM.dd}"

setup.ilm.enabled: false
setup.template.enabled: false
http.enabled: true
http.host: 127.0.0.1
```

#### Shared data directories

An infrastructure service or managed nginx can declare a persistent writable directory with `data!/container/path=name`. Other services mount it read-only with `data!/container/path=service:name`. In this example, `nginx:access` selects the `access` directory declared by nginx. Multiple readers and forward references are supported. Template `[data]` directories stay private.

- The executor prepares directories before startup. Sharing adds no startup dependency. Files may appear later. Declare a separate dependency if the reader requires a healthy service.
- Each target must be an absolute container path and cannot overlap another mount or configuration file. Values accept only names and references. Host paths, self-references, unknown directories and additional access flags are rejected.
- The writer cannot set `storage=temporary`. A reader’s `storage` applies to its own data only. A normal uninstall preserves shared directories. Explicit purge handles them with the owning installation.

### Zipkin

```ini
[zipkin]
settings=sampling=1.0
```

Send traces to `http://zipkin:9411/api/v2/spans` and view them at `http://127.0.0.1:9411/`. The `sampling` parameter controls the collector sample rate. The default in-memory store loses traces on restart.

## Custom template format

Set template=PATH on an infrastructure component, relative to final source, or use a built-in template name for an alias component. Templates use Core Profile with version=1, without imports, inheritance or executable lifecycle hooks.

```ini
version=1
image=docker.io/library/redis
tag=8.4
kind=infrastructure
platforms=x64;arm64
command=["redis-server"]
health=["CMD","redis-cli","ping"]
data-owner=redis

[ports]
default=127.0.0.1:6379:6379

[data]
data=/data

[settings maxmemory]
argument=--maxmemory
```

This illustrates the format. Built-in Redis/Valkey persistence/authentication transformations are selected by template identity; a custom file does not gain them merely by using the same image.

### Root fields

| Field | Meaning / default |
| --- | --- |
| version | Template protocol; must be 1 |
| image | Fully qualified default repository, overridable by the component’s `repository` |
| tag | Optional literal image tag, case preserved. The final fallback is `latest`. Empty values, variables and references containing a repository are invalid |
| kind | infrastructure (default) or ingress; not application |
| platforms | Semicolon-separated x64/arm64; both by default |
| entrypoint, command, health | JSON string arrays preserving argument boundaries |
| workdir, user | Container working directory and execution user |
| data-owner | Data account or numeric UID:GID; accounts/groups resolve from the pinned image |
| restart | Normal runtime policy, default unless-stopped; executor controls maintenance policy |
| stop-signal | Defaults to SIGTERM |
| health-timeout | Seconds, default 5 |
| dependencies | Semicolon-separated local dependencies such as `store`, `store:healthy` and `store:initialized` |

### Sections

| Section | Contents |
| --- | --- |
| [environment] | Default environment values |
| [ports] | Named `[IPv4:]host-port:container-port[/tcp\|udp]` mappings; omitted address means 0.0.0.0 |
| [data] | Stable mount ID → absolute Linux container path |
| [configuration] | Absolute container file path → local file relative to the template, copied unchanged and mounted read-only |
| [settings NAME] | environment and/or argument mapping, with optional variable, default, required=true, semicolon-separated choices and the service reference fields `reference`, `port`, `state` and `format` |

A port named default creates the port parameter. Other names create NAME-port parameters, unpublished unless a settings declaration provides a default. Data mounts provide storage. Unknown parameters/fields fail.

Values are selected from explicit settings, the corresponding explicit environment! value, variable binding, then default. Explicit emptiness blocks fallback; an existing empty variable stays empty. Conflicting simultaneous parameter/environment values fail. Environment values not managed by parameters can be overridden directly. Derived environment is not duplicated in completed manifests, preventing replay from overriding edited settings.

`make` evaluates ordinary template values against the manifest variable view, supporting `${name}`, `${namespace:name}` and literal escapes. The `format` field on a service reference uses its own local variables. Fixed metadata uses literal values. JSON arrays are parsed before evaluating individual elements, so quotes inside variables cannot change argument boundaries. Only configuration input paths are evaluated; file contents are copied unchanged. Targets do not evaluate values again.

### Service references

In a `[settings NAME]` section, `reference` specifies the required target template. The parameter value selects a service declared on the same node. A service can refer to another service declared later. This example shows a parameter in `client.template`.

```ini
[settings cache]
reference=redis
port=default
environment=CACHE_ADDRESS
default=redis
```

To rename Redis and disable host publication, give the client the actual service name in the `.container` file.

```ini
[client]
template=client.template
settings=cache=store

[store]
template=redis
settings=port=none
```

The client receives `CACHE_ADDRESS=store:6379` and depends on `store`. Changing the host publication to `settings=port=16379` still gives the client `store:6379`. The manifest keeps `cache=store` for editing and replay.

| Template field | Rules |
| --- | --- |
| `reference` | Built-in template name or custom template path. Built-in names are case-insensitive. Custom paths resolve against the final `source`, just like the component’s `template`. The target must use that template |
| `port` | Optional, requires `reference`. Specify a name from the target’s `[ports]` section such as `default` or `admin` to include its container port. Omit it to pass only the service name |
| `state` | Optional, requires `reference`. Defaults to `healthy`. Use `initialized` to also require a migration that provides this service’s initialization state |
| `format` | Optional, requires `reference`. Supply a nonempty template expression. Omit it to pass the service name or the internal address with its port |

For example, this parameter maps `settings=server=store` to two separate command arguments, `--cache-host` and `store`.

```ini
[settings server]
reference=redis
argument=--cache-host
required=true
```

- `reference`, `port` and `state` take nonempty literals. The service name follows the usual parameter precedence and supports variables, `choices`, `required` and explicit `environment!` values. Supply the service name in `environment!` as well. A parameter can populate both an environment variable and a command argument.
- An unset optional reference adds no dependency. An explicit empty value also blocks fallback. A missing required parameter produces a warning and a draft during `plan` and fails the build. A service name containing variables stays in the draft as an expression and is evaluated and validated at build time.
- References to the same service merge with existing `dependencies`. The tool never adds a missing target. Missing services, template mismatches, application targets, undeclared ports, dependency cycles and dependencies on a later installation stage fail the build. Use a separate ordinary parameter for external addresses.
- Before starting an infrastructure service, the executor waits for its direct dependencies to pass their container health checks. In the example, `client` starts once `store` is healthy. Use a `health` command or an image health check that reflects the upstream service’s readiness. Peers that need to start together should avoid mutual startup dependencies.

#### Referencing an initialized service

```ini
[settings mysql]
reference=mysql
port=default
state=initialized
environment=DATABASE_ADDRESS
required=true
```

With `settings=mysql=store`, the client receives `DATABASE_ADDRESS=store:3306` and waits for `store:initialized`. When a template targets the same service more than once, `initialized` takes precedence. A component can override this requirement with `dependencies=store:healthy` in the manifest. Repeating the same explicit state for a target has no additional effect. Declaring both states for that target in one component is an error. See [Migrations](../README.md#migrations) for the corresponding migration declaration.

#### Formatting a service reference

When a client needs a JDBC URL, set `format` on the reference and declare the database name and character set in the same template.

```ini
[settings mysql]
reference=mysql
port=default
format=jdbc:mysql://${address}/${settings:database}?characterEncoding=${settings['db-charset']}
environment=SPRING_DATASOURCE_URL
required=true

[settings database]
default=xxl_job_db

[settings db-charset]
default=UTF-8
```

For a MySQL service named `store`, setting `settings=mysql=store;database=job_stage` on the client gives `SPRING_DATASOURCE_URL` the value `jdbc:mysql://store:3306/job_stage?characterEncoding=UTF-8`. An `argument` mapping passes the entire result as one argument. To wait for schema initialization, add `state=initialized` to `[settings mysql]` and declare a migration that provides that state.

| Expression | Meaning | Example value |
| --- | --- | --- |
| `${host}` | Referenced service name | `store` |
| `${port}` | Container port number selected by `port`. Using this variable without selecting a port is an error | `3306` |
| `${address}` | Default internal address. Equals `${host}` when no port is selected | `store:3306` |
| `${settings:database}` | A parameter of the referencing component, even when declared later in the template | `job_stage` |
| `${settings['db-charset']}` | A parameter with a hyphen in its name, looked up by its exact key | `UTF-8` |

Only these local variables are available to `format`. To use a manifest or environment variable, bind it to a parameter of the referencing component first. Values are inserted literally without recursive expansion or automatic URL encoding. Unset or explicitly empty optional references skip formatting. The manifest keeps the service name and individual parameters so replay can regenerate the result. Errors in expressions and missing values identify the component and the affected `NAME.format` field.

### Template scope

Application startup, runtimes and Web handoff are outside template extensions; see [Implementation](implementation.md#applications-web-and-service-preparation). Raw Compose/Pod YAML is not accepted as service input. There is no generic config parameter, template inheritance or resource-limit configuration entry.
