[English](templates.md) | [简体中文](templates.zh-Hans.md)

# 服务模板参考

日常参数用法见 [README](../README.zh-Hans.md#内置服务)。本文补充仓库、端口、参数映射及自定义模板格式。内置定义位于 [templates](../templates)，由 [TemplateCatalog](../src/TemplateCatalog.cs)、[ServiceOptions](../src/ServiceOptions.cs) 和 [ServiceImagePreparer](../src/ServiceImagePreparer.cs) 消费。模板声明不代表所有镜像 tag 和平台组合均已通过实际运行验证。

## 内置仓库与存储

`image` 只写仓库，默认镜像标签单独写在模板根字段 `tag`。组件显式标签和项目默认值优先，详见[服务默认值与变量](../README.zh-Hans.md#服务默认值与变量)。

下表数据路径位于容器内。宿主持久目录为 `/var/lib/containerizer/data/<name>/<service>/`，多数据挂载时追加稳定挂载 ID。

| 服务 | 默认仓库 | 声明架构 | 容器数据路径 |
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

nginx 根据应用托管资产规划入口；caddy/haproxy 使用其自身模板，不读取 nginx 的 .bindings。应用本身不使用基础服务模板。

## 参数映射

下表是模板声明的全部环境/命令参数。未设置的可选参数不输出，沿用镜像行为；显式空值保留，必填空值在 make 拒绝。值均为字符串，镜像负责密码策略、单位及参数组合约束。变量绑定列之外的参数不会仅因同名 .env 变量存在而自动取值。

| 服务 | 参数 | 环境变量或命令参数 | 默认值 | 变量绑定 | 要求 |
| --- | --- | --- | --- | --- | --- |
| `canal-server` | `mysql` | `canal.instance.master.address` | `mysql` | — | 必填服务引用 |
| `canal-server` | `destination` | `canal.destinations` | `example` | — | 必填 |
| `canal-server` | `user` | `canal.instance.dbUsername` | `canal` | — | 必填 |
| `canal-server` | `password` | `canal.instance.dbPassword` | — | — | 必填 |
| `canal-server` | `server-id` | `canal.instance.mysql.slaveId` | — | — | 可选 |
| `canal-server` | `filter` | `canal.instance.filter.regex` | — | — | 可选 |
| `canal-server` | `exclude` | `canal.instance.filter.black.regex` | — | — | 可选 |
| `consul-client` | `server` | `-retry-join` | `consul-server` | — | 必填服务引用 |
| `consul-client`、`consul-server` | `datacenter` | `-datacenter` | `dc1` | — | 必填 |
| `consul-client`、`consul-server` | `node` | `-node` | 容器主机名 | — | 可选 |
| `elasticsearch` | `password` | `ELASTIC_PASSWORD` | — | — | 必填 |
| `filebeat` | `logstash` | `LOGSTASH_HOST` | `logstash` | — | 内置配置使用的服务引用 |
| `filebeat` | `elasticsearch` | `ES_HOSTS` | — | — | 直连配置使用的服务引用 |
| `filebeat` | `path` | `LOG_PATH` | `/logs/*.log` | — | 必填 |
| `grafana` | `admin-password` | `GF_SECURITY_ADMIN_PASSWORD` | — | — | 必填 |
| `kibana` | `elasticsearch` | `ELASTICSEARCH_HOSTS` | `elasticsearch` | — | 必填服务引用 |
| `kibana` | `user` | `ELASTICSEARCH_USERNAME` | `kibana_system` | — | 必填 |
| `kibana` | `password` | `ELASTICSEARCH_PASSWORD` | — | — | 必填 |
| `kibana` | `language` | `I18N_LOCALE` | `en` | — | 可选 |
| `logstash` | `elasticsearch` | `ES_HOSTS` | `elasticsearch` | — | 必填服务引用 |
| `logstash` | `user` | `ES_USER` | — | — | 必填 |
| `logstash` | `password` | `ES_PASSWORD` | — | — | 必填 |
| `mariadb` | `root-password` | `MARIADB_ROOT_PASSWORD` | — | — | 必填 |
| `mariadb` | `database` | `MARIADB_DATABASE` | — | — | 可选 |
| `mariadb` | `user` | `MARIADB_USER` | — | — | 可选 |
| `mariadb` | `password` | `MARIADB_PASSWORD` | — | — | 可选 |
| `mongodb` | `root-user` | `MONGO_INITDB_ROOT_USERNAME` | — | — | 必填 |
| `mongodb` | `root-password` | `MONGO_INITDB_ROOT_PASSWORD` | — | — | 必填 |
| `mysql` | `root-password` | `MYSQL_ROOT_PASSWORD` | — | `mysql:root_password` | 必填 |
| `mysql` | `database` | `MYSQL_DATABASE` | — | — | 可选 |
| `mysql` | `user` | `MYSQL_USER` | — | — | 可选 |
| `mysql` | `password` | `MYSQL_PASSWORD` | — | — | 可选 |
| `nacos` | `mode` | `MODE` | `standalone` | — | 可选 |
| `nacos` | `auth-token` | `NACOS_AUTH_TOKEN` | — | — | 必填 |
| `nacos` | `identity-key` | `NACOS_AUTH_IDENTITY_KEY` | — | — | 必填 |
| `nacos` | `identity-value` | `NACOS_AUTH_IDENTITY_VALUE` | — | — | 必填 |
| `opensearch` | `password` | `OPENSEARCH_INITIAL_ADMIN_PASSWORD` | — | — | 必填 |
| `postgresql` | `password` | `POSTGRES_PASSWORD` | — | — | 必填 |
| `postgresql` | `user` | `POSTGRES_USER` | `postgres` | — | 可选 |
| `postgresql` | `database` | `POSTGRES_DB` | `postgres` | — | 可选 |
| `rabbitmq` | `user` | `RABBITMQ_DEFAULT_USER` | — | — | 必填 |
| `rabbitmq` | `password` | `RABBITMQ_DEFAULT_PASS` | — | — | 必填 |
| `redis` | `maxmemory` | `--maxmemory` | — | — | 可选 |
| `redis` | `maxmemory-policy` | `--maxmemory-policy` | — | — | 可选 |
| `rocketmq-broker` | `namesrv` | `NAMESRV_ADDR` | `rocketmq-namesrv` | — | 必填服务引用 |
| `rocketmq-dashboard` | `namesrv` | `ROCKETMQ_CONFIG_NAMESRVADDRS` | `rocketmq-namesrv` | — | 必填服务引用 |
| `rocketmq-dashboard` | `proxy` | `ROCKETMQ_CONFIG_PROXYADDRS` | `rocketmq-broker` | — | 可选服务引用 |
| `rustfs` | `access-key` | `RUSTFS_ACCESS_KEY` | — | `rustfs:access_key` | 必填 |
| `rustfs` | `secret-key` | `RUSTFS_SECRET_KEY` | — | `rustfs:secret_key` | 必填 |
| `sqlserver` | `password` | `MSSQL_SA_PASSWORD` | — | — | 必填 |
| `sqlserver` | `accept-eula` | `ACCEPT_EULA` | — | — | 必填 |
| `valkey` | `maxmemory` | `--maxmemory` | — | — | 可选 |
| `valkey` | `maxmemory-policy` | `--maxmemory-policy` | — | — | 可选 |
| `xxl-job-admin` | `mysql` | `SPRING_DATASOURCE_URL` | `mysql` | — | 必填服务引用 |
| `xxl-job-admin` | `database` | 用于 JDBC 地址 | `xxl_job` | — | 必填 |
| `xxl-job-admin` | `user` | `SPRING_DATASOURCE_USERNAME` | — | — | 必填 |
| `xxl-job-admin` | `password` | `SPRING_DATASOURCE_PASSWORD` | — | — | 必填 |
| `xxl-job-admin` | `language` | `XXL_JOB_I18N` | `zh_CN` | — | 可选 |
| `xxl-job-admin` | `retention` | `XXL_JOB_LOGRETENTIONDAYS` | `30` | — | 可选 |
| `zipkin` | `sampling` | `COLLECTOR_SAMPLE_RATE` | `1.0` | — | 可选 |

通用参数及专用转换：

| 参数 | 语义 |
| --- | --- |
| port | 默认端口发布；除 nginx 外接受整数、IPv4:端口、[IPv6]:端口或 none |
| storage | 有可写数据目录时提供，默认 persistent。temporary 只适用于私有数据，不能与共享目录的写入声明同时使用 |
| Redis/Valkey persistence | both（默认）、rdb、aof、none；RDB 周期为 `3600 1 300 100 60 10000`，AOF 使用 everysec |
| Redis/Valkey password | 默认空/无认证；非空设置 requirepass，并同步带认证的健康检查 |
| nginx port | 逗号分隔的原监听端口:宿主端口，如 `80:18080,443:none`；未覆盖的端口保持原号 |

persistence=none 关闭自动快照/AOF，不删除旧文件或禁止手动保存。password 只处理简单密码认证，不生成 ACL 多用户配置。maxmemory 及其策略按所选镜像的语法填写。SQL Server accept-eula 须由操作者根据许可设置；数据库初始化参数不会自动更新已有数据中的凭据。

辅助端口如下，发布本身不会启用镜像缺少的功能：

| 服务 | 参数 | 容器端口 | 默认宿主发布 |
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

RabbitMQ 管理入口需要启用管理功能的镜像；Nacos 控制台端口针对其相应镜像布局，客户端 gRPC 的端口偏移仍由操作者配置。TDengine 6041 同时承载 REST 和 `/rest/ws`，6060 控制台要求镜像包含并启动 Explorer。RustFS 控制台使用 `/rustfs/console/`，根路径可能返回 S3 响应。自动端口避让不改写客户端配置。

### Consul

`consul-server` 启动只有一个 Server 的集群，`consul-client` 通过 `server` 引用它。两者默认使用同一官方镜像标签，各自挂载独立的 `/consul/data`。这种部署不提供高可用保障。

```ini
[registry]
template=consul-server
settings=port=none;datacenter=stage;node=server01

[consul-agent]
template=consul-client
settings=server=registry;datacenter=stage;node=agent01
```

`server` 填写服务名。Containerizer 为 Client 生成 `-retry-join registry`，等 Server 通过健康检查后再启动 Client。即使将 Server 的宿主端口改为 `18500`，加入地址仍为 `registry`。应用连接 `consul-agent:8500`。如需仅在容器网络内使用，可为 Client 也设置 `port=none`。

Server 重启后如果地址发生变化，Client 需要一段时间才能重新发现它。请等 Client 上的 `consul catalog nodes` 查询成功后再恢复访问。

两个角色的 `datacenter` 必须相同，`node` 在集群内必须唯一。省略 `node` 时，Consul 采用容器主机名，重建容器后名称可能变化。需要固定名称时请显式设置。部署多个 Client 时，请为每个 Client 分配不同的宿主端口或关闭发布。

`consul` 使用 `agent -dev`，只供独立开发使用，不能作为 `server` 的引用目标。已有 `[consul]` 节如需改用持久化 Server，可以保留节名，设置 `template=consul-server`，并在 Client 中设置 `settings=server=consul`。开发模式中的内存数据不会自动迁移。

### RocketMQ

单机部署使用一个 NameServer 和一个启用内嵌 Proxy 的 Broker。两个模板默认使用同一官方镜像标签。自行覆盖标签时，请为两个角色选择兼容的版本。

`namesrv` 填写使用 `rocketmq-namesrv` 模板的服务名，省略端口。下例只向宿主发布 Proxy 的 gRPC 端口。

```ini
[queue]
template=rocketmq-broker
settings=namesrv=registry;port=none;grpc-port=18081

[registry]
template=rocketmq-namesrv
settings=port=none
```

Containerizer 为 `queue` 设置 `NAMESRV_ADDR=registry:9876`，等 `registry` 通过健康检查后再启动 `queue`。即使将 NameServer 的设置改成 `port=19876`，内部地址也不变。NameServer 的健康检查连接 9876 端口。Broker 的健康检查连接自身的 10911 端口和内嵌 Proxy 的 8080（Remoting）、8081（gRPC）端口，每次启动还要等 NameServer 列出当前 Broker。两项检查都不收发消息。

gRPC 客户端在容器网络内连接 `queue:8081`，在宿主机上连接 `127.0.0.1:18081`。直接向 NameServer 查询路由的客户端还需能访问它返回的 Broker 地址，宿主端口映射不会改写该地址。

#### RocketMQ Dashboard

在上例中追加以下服务节，即可通过容器网络访问 `console:9191`。

```ini
[console]
template=rocketmq-dashboard
settings=namesrv=registry;proxy=queue;port=none
environment!SERVER_PORT=9191
```

Dashboard 等待两个服务就绪，通过 `registry:9876` 连接 NameServer，通过 `queue:8080` 连接 Proxy 的 Remoting 端点。`proxy` 填写 Broker 服务名。Dashboard 无需向宿主发布 `remoting-port` 或 `grpc-port`。显式填写 `proxy=` 可清除默认 Proxy 引用及对应的启动依赖，此时控制台仍可能显示镜像自带的本机 Proxy 地址。

HTTP 健康检查读取 `SERVER_PORT`，默认值为 8082。仅在 `port=none` 且只需容器内访问时覆盖该变量。如果只想将宿主端口改为 9191，请省略 `environment!SERVER_PORT`，设置 `settings=namesrv=registry;proxy=queue;port=9191`，容器仍监听 8082。

### Canal 与 XXL-JOB

下面的清单片段使用一次升迁准备复制账号和调度表。两个服务默认等待 MySQL 达到 `initialized`。若数据库已由外部初始化，可省略升迁，并在这两个组件中分别写入 `dependencies=store:healthy`。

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

- Canal Server 使用 MySQL 的容器端口。启用 Binlog，推荐 `ROW` 和 `FULL` 行镜像。为复制账号授予目标库读取权限和所需复制权限，给不同订阅方分配独立的 `server-id`。单实例用 `destination` 命名，`filter` 与 `exclude` 传入 Canal 的表名正则表达式。持久目录用于保存位点与表结构历史。订阅端连接 `canal-server:11111`，指标位于 `http://canal-server:11112/metrics`。健康检查验证监听和实例指标，实际复制进度还要通过 Binlog 指标或消费端确认。
- XXL-JOB Admin 使用与镜像匹配的[官方发行版](https://github.com/xuxueli/xxl-job/releases)中的 `doc/db/tables_xxl_job.sql`。模板只负责连接现有库。初始化后修改初始管理凭据，并在执行器组内配置通信令牌。上例控制台位于 `http://127.0.0.1:35888/xxl-job-admin/`，容器内端口仍为 `8080`。默认镜像只提供 x64。

### Elastic 日志采集

Elasticsearch、Kibana、Logstash 和 Filebeat 默认使用配套版本。覆盖标签时请一起核对。以下片段适用于已有 Web 应用和托管 nginx 的清单。先准备含 Elasticsearch 服务名的服务端证书、私钥和签发 CA。组件改名时，同步调整证书名称和引用参数。将组合后的清单和归档作为敏感文件保管。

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

1. 在 Elasticsearch 中设置 `kibana_system` 的密码，并创建有权写入 `logs-*` 的 Logstash 账号。示例使用集群 `monitor` 权限及对应索引的写入、建索引和管理权限。`settings` 中的密码用于连接，账号和权限由初始化流程维护。新库可通过[升迁](../README.zh-Hans.md#升迁)提供 `elasticsearch:initialized`，并在 Kibana 与 Logstash 各自声明 `dependencies=elasticsearch:initialized`。
2. 在应用提供的 nginx 配置中将访问日志写入 `/var/log/site/access.log`，确保 Filebeat 运行用户有目录遍历和文件读取权限。Filebeat 默认采集 `/logs/*.log`，保存自己的读取位点，通过 `logstash:5044` 投递。默认文件指纹需要累积足够的内容，小文件可能要等到达到指纹长度才开始采集。
3. 内置 [Pipeline](../templates/elastic/logstash.conf) 校验 Elasticsearch 的 HTTPS 证书，要求上例中的 CA 文件，按天写入 `logs-*`。在 Kibana 的 `http://127.0.0.1:5601` 中为它创建数据视图。Beats 输入面向内部网络，示例关闭宿主发布。
4. 如需自己的处理规则，用 `file!/usr/share/logstash/pipeline/logstash.conf=./pipeline.conf` 精确替换。采集设置同理，可用 `file!/usr/share/filebeat/filebeat.yml=./filebeat.yml` 替换[内置配置](../templates/elastic/filebeat.yml)。配置文件按原文复制，由镜像读取其中的变量。自定义配置应保留健康检查所需的监听端口和本地监测接口。

#### Filebeat 直连 Elasticsearch

如果日志无需经 Logstash 处理，可以从上例移除 `[logstash]`，并用下面的组件替换原来的 `[filebeat]`。显式清空 `logstash` 会取消默认引用和对应的启动依赖。此时必须同时提供适用于 Elasticsearch 的输出配置。请给写入账号授予 `direct-*` 索引的相应权限。

```ini
[filebeat]
settings=logstash=;elasticsearch=elasticsearch
data!/logs=nginx:access
environment!ES_USER=writer
environment!ES_PASSWORD=${logs:password}
file!/usr/share/filebeat/ca.crt=./tls/ca.crt
file!/usr/share/filebeat/filebeat.yml=./direct.yml
```

将以下内容保存为 `direct.yml`。如果账号由升迁创建，请在 Filebeat 组件中增加 `dependencies=elasticsearch:initialized`。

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

#### 共享数据目录

基础服务和托管 nginx 可用 `data!/容器路径=目录名` 声明一个持久的写入目录，其他服务用 `data!/容器路径=服务名:目录名` 只读挂载。上例中 `nginx:access` 表示 nginx 声明的 `access`。可有多个读取方，允许先写引用后写声明。普通模板的 `[data]` 目录保持私有。

- 目录由工具在启动前准备，共享本身不产生启动依赖。文件可能稍后才出现。需要等待服务健康时另行声明依赖。
- 路径必须是容器内绝对路径，不能与配置文件或其他挂载重叠。值只接受名称或引用，不接受宿主路径、自引用、未知目录及额外的读写选项。
- 写入方不能使用 `storage=temporary`。读取方的 `storage` 仅控制它自己的数据。普通卸载保留共享目录，显式清理随写入方所属的应用执行。

### Zipkin

```ini
[zipkin]
settings=sampling=1.0
```

应用可向 `http://zipkin:9411/api/v2/spans` 提交追踪数据，通过 `http://127.0.0.1:9411/` 查询。`sampling` 控制采集端采样比例。默认内存存储，重启后不保留追踪数据。

## 自定义模板格式

在基础服务组件中使用 `template=路径`，路径相对于最终 source；也可使用内置模板名作为别名组件的模板。模板采用 Core Profile，固定 `version=1`，不导入其他文件、不提供继承或可执行生命周期钩子。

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

此示例展示模板格式；内置 Redis/Valkey 的特殊持久化和认证处理以模板身份识别，自定义文件不会仅因 image 相同而自动获得这些转换。

### 根字段

| 字段 | 含义 / 默认值 |
| --- | --- |
| version | 模板协议，必须为 1 |
| image | 完整默认仓库，可由组件 `repository` 覆盖 |
| tag | 可选的默认镜像标签，按字面值读取，保留大小写。省略时最终回退到 `latest`。空值、变量和带仓库的引用均无效 |
| kind | infrastructure（默认）或 ingress；不能为 application |
| platforms | 分号分隔的 x64/arm64，默认两者 |
| entrypoint、command、health | JSON 字符串数组，保留参数边界 |
| workdir、user | 容器工作目录、运行用户 |
| data-owner | 数据目录账号或数字 UID:GID；从固定镜像解析账号/组 |
| restart | 正常运行策略，默认 unless-stopped；维护策略由执行器控制 |
| stop-signal | 默认 SIGTERM |
| health-timeout | 秒数，默认 5 |
| dependencies | 分号分隔的本节点服务依赖，支持 `store`、`store:healthy`、`store:initialized` |

### 段落

| 段落 | 内容 |
| --- | --- |
| [environment] | 默认环境项 |
| [ports] | 命名的 `[IPv4:]宿主端口:容器端口[/tcp\|udp]`；省略地址时为 0.0.0.0 |
| [data] | 稳定挂载 ID → Linux 容器绝对路径 |
| [configuration] | 容器文件绝对路径 → 相对于模板的本地文件，原样复制并只读绑定 |
| [settings 参数名] | environment 和/或 argument 映射，可带 variable、default、required=true、分号分隔的 choices，以及服务引用字段 `reference`、`port`、`state`、`format` |

default 命名端口产生 port 参数，其余命名端口产生 名称-port，后者默认不发布，除非 settings 声明默认值。有 data 时提供 storage，未知参数/字段报错。

参数值依次选择：显式 settings、对应的显式 environment!、variable 绑定、default。显式空值阻止回退；变量存在但为空仍为空。参数与显式环境同时提供且值冲突时报错；不由参数管理的环境项可直接覆盖。工具派生环境不重复写入完成清单，避免回放覆盖编辑后的 settings。

`make` 对普通模板值使用清单变量视图求值，支持 `${name}`、`${namespace:name}` 及字面转义。服务引用的 `format` 使用独立的局部变量。固定元数据使用普通字面值。JSON 数组先解析再逐项求值，变量中的引号不会改变参数边界。配置文件只对输入路径求值，正文原样复制。现场不再次求值。

### 服务引用

在 `[settings 参数名]` 中用 `reference` 约束目标模板，用参数值选定本节点中实际声明的服务。服务可以先引用后声明。下例是 `client.template` 的参数片段。

```ini
[settings cache]
reference=redis
port=default
environment=CACHE_ADDRESS
default=redis
```

在 `.container` 中为 Redis 改名并关闭宿主发布时，只需在引用方填写一次实际服务名。

```ini
[client]
template=client.template
settings=cache=store

[store]
template=redis
settings=port=none
```

`client` 获得 `CACHE_ADDRESS=store:6379`，并自动依赖 `store`。把 `store` 的宿主发布改为 `settings=port=16379`，内部地址仍为 `store:6379`。清单始终记录 `cache=store`，可以直接编辑和回放。

| 模板字段 | 规则 |
| --- | --- |
| `reference` | 内置模板名或自定义模板文件路径。内置名称忽略大小写，自定义路径与组件的 `template` 一样相对于最终 `source` 解析。目标必须使用指定模板 |
| `port` | 可选，仅与 `reference` 配合。填写目标模板 `[ports]` 中的名称，如 `default` 或 `admin`。取对应的容器端口，省略时仅传递服务名 |
| `state` | 可选，仅与 `reference` 配合。默认 `healthy`。指定 `initialized` 时还须有升迁任务提供该服务的初始化状态 |
| `format` | 可选，仅与 `reference` 配合。填写非空模板表达式，省略时传递服务名或带端口的内部地址 |

例如，以下参数将 `settings=server=store` 映射为两个独立的命令参数 `--cache-host` 和 `store`。

```ini
[settings server]
reference=redis
argument=--cache-host
required=true
```

- `reference`、`port` 和 `state` 均为非空字面值。服务名沿用参数取值顺序，支持变量、`choices`、`required` 和显式 `environment!`。使用 `environment!` 时同样填写服务名。参数可同时映射到环境变量和命令参数。
- 可选引用未赋值时跳过。显式空值阻止默认值回退，也不建立依赖。缺少必填参数时，`plan` 提示并保留草稿，制作时失败。包含变量的服务名在草稿中保留原表达式，制作时求值并校验。
- 指向同一服务的引用与已有 `dependencies` 合并。工具不会自动添加目标服务。服务缺失、模板不符、引用应用组件、端口未声明、依赖循环或依赖更晚的安装阶段都会导致制作失败。外部地址应使用单独的普通参数。
- 基础服务启动前，执行器等待其直接依赖的容器健康检查通过。上例中，`store` 健康后才启动 `client`。请为上游服务配置能反映实际就绪条件的 `health`，或使用镜像自带的健康检查。需要共同启动的对等节点应避免相互声明启动依赖。

#### 引用已初始化的服务

```ini
[settings mysql]
reference=mysql
port=default
state=initialized
environment=DATABASE_ADDRESS
required=true
```

填写 `settings=mysql=store` 时，传入 `DATABASE_ADDRESS=store:3306`，并等待 `store:initialized`。同一模板对一个目标的多个依赖合并，优先采用 `initialized`。组件可在清单中用 `dependencies=store:healthy` 覆盖该要求。同一组件显式重复声明同一状态时会合并，显式声明两种不同状态时会报错。声明初始化任务的示例见[升迁](../README.zh-Hans.md#升迁)。

#### 格式化服务引用

客户端需要完整的 JDBC URL 时，可以在引用参数上声明 `format`，并在同一模板中声明数据库名和字符集。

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

假设 MySQL 服务名为 `store`，客户端填写 `settings=mysql=store;database=job_stage`，则 `SPRING_DATASOURCE_URL` 的值为 `jdbc:mysql://store:3306/job_stage?characterEncoding=UTF-8`。映射到 `argument` 时，整个结果作为一个参数传递。若还需要等待建表完成，可在 `[settings mysql]` 中加上 `state=initialized`，并声明提供该状态的升迁任务。

| 表达式 | 含义 | 示例值 |
| --- | --- | --- |
| `${host}` | 引用的服务名 | `store` |
| `${port}` | `port` 选定的容器端口号，未指定端口时使用此变量会报错 | `3306` |
| `${address}` | 默认内部地址，未指定端口时等同于 `${host}` | `store:3306` |
| `${settings:database}` | 引用方组件的参数值，允许在模板后文声明 | `job_stage` |
| `${settings['db-charset']}` | 按原名读取含连字符的参数 | `UTF-8` |

`format` 只能使用上述局部变量。需要从清单变量或环境取值时，先将它绑定到引用方的参数。参数内容按字面值插入，不递归展开，也不自动进行 URL 编码。未设置或显式清空的可选引用跳过格式化。清单保留服务名和各个参数值，回放时重新生成结果。格式表达式有误或引用了不存在的值时，错误会指出组件和对应的 `参数名.format`。

### 模板边界

应用启动、运行时及 Web 交接不属于模板扩展，见 [实现说明](implementation.zh-Hans.md#应用web-与服务准备)。不支持把原始 Compose/Pod YAML 作为服务输入，也没有通用 config 参数、模板继承或资源限制配置入口。
