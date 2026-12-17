using System;
using System.IO;
using System.Linq;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Fact]
	public void DatabaseClientsUseInitializedMySqlAndKeepTheirOwnSettings()
	{
		var input = this.Write("input.container", $"""
			name=demo
			version=1.0
			source=.
			migration#1={this.WriteMigration("1.0")}
			migration#1.dependencies=store:healthy
			migration#1.provides=store:initialized

			[canal-server]
			settings=mysql=store;destination=events;user=reader;password=read;server-id=77;filter=orders;exclude=jobs;metrics-port=19112

			[xxl-job-admin]
			settings=mysql=store;user=jobs;password=job;database=dispatch;retention=12;port=35888

			[store]
			template=mysql
			settings=port=none;root-password=test
			""");
		var manifest = ManifestFactory.Create(CreateContext(input), make: true);
		var services = ServicePlanner.Prepare(manifest);
		var canal = services[0];
		var admin = services[1];

		Assert.Equal(["store:initialized"], canal.Plan.Dependencies);
		Assert.Equal(["store:initialized"], admin.Plan.Dependencies);
		Assert.Equal("store:3306", canal.Environment["canal.instance.master.address"]);
		Assert.Equal("events", canal.Environment["canal.destinations"]);
		Assert.Equal("77", canal.Environment["canal.instance.mysql.slaveId"]);
		Assert.Equal("reader", canal.Environment["canal.instance.dbUsername"]);
		Assert.Equal("read", canal.Environment["canal.instance.dbPassword"]);
		Assert.Equal("orders", canal.Environment["canal.instance.filter.regex"]);
		Assert.Equal("jobs", canal.Environment["canal.instance.filter.black.regex"]);
		Assert.Equal(Assert.Single(canal.Plan.Mounts).Target, canal.Environment["canal.file.data.dir"]);
		Assert.Equal(19112, canal.Plan.Ports.Single(port => port.Container == 11112).Host);
		Assert.Equal("jdbc:mysql://store:3306/dispatch?characterEncoding=UTF-8", admin.Environment["SPRING_DATASOURCE_URL"]);
		Assert.Equal("jobs", admin.Environment["SPRING_DATASOURCE_USERNAME"]);
		Assert.Equal("12", admin.Environment["XXL_JOB_LOGRETENTIONDAYS"]);
		Assert.Equal(35888, Assert.Single(admin.Plan.Ports).Host);
		Assert.Equal(8080, Assert.Single(admin.Plan.Ports).Container);

		var file = manifest.Prepare(manifest["output"]);
		var replay = ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(file), make: true));
		Assert.Equal(canal.Environment, replay[0].Environment);
		Assert.Equal(admin.Environment, replay[1].Environment);
	}

	[Theory]
	[InlineData("canal-server")]
	[InlineData("xxl-job-admin")]
	public void DatabaseClientsRequireInitializationUnlessExplicitlyOverridden(string template)
	{
		var manifest = this.Create("mysql", template);
		Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		manifest.Components[1]["dependencies"] = "mysql:healthy";
		Assert.Equal(["mysql"], ServicePlanner.Prepare(manifest)[1].Plan.Dependencies);
	}

	[Fact]
	public void ElasticClientsConnectToNamedServicesWithoutPublishingPorts()
	{
		this.Write("trust.pem", "test certificate");
		var input = this.Write("input.container", """
			name=demo
			version=1.0
			source=.
			[filebeat]
			settings=logstash=collector;path=/logs/access*.log
			data!/logs=producer:events
			[kibana]
			settings=elasticsearch=search;language=zh-CN;password=view
			[collector]
			template=logstash
			settings=elasticsearch=search;port=none;user=writer;password=write
			file!/usr/share/logstash/config/ca.crt=trust.pem
			[search]
			template=elasticsearch
			settings=port=none;password=secret
			[producer]
			template=redis
			data!/var/log/site=events
			""");
		var services = ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), make: true));
		var beat = services[0];
		var kibana = services[1];
		var collector = services[2];

		Assert.Equal(["collector"], beat.Plan.Dependencies);
		Assert.Equal("collector:5044", beat.Environment["LOGSTASH_HOST"]);
		Assert.Equal("/logs/access*.log", beat.Environment["LOG_PATH"]);
		Assert.Empty(beat.Plan.Ports);
		Assert.Equal(["search"], kibana.Plan.Dependencies);
		Assert.Equal("https://search:9200", kibana.Environment["ELASTICSEARCH_HOSTS"]);
		Assert.Equal("kibana_system", kibana.Environment["ELASTICSEARCH_USERNAME"]);
		Assert.Equal("zh-CN", kibana.Environment["I18N_LOCALE"]);
		Assert.Equal(["search"], collector.Plan.Dependencies);
		Assert.Equal("https://search:9200", collector.Environment["ES_HOSTS"]);
		Assert.All(services.Take(4), service => Assert.Equal("9.6.0", service.Plan.Image.SourceTag));
		Assert.Contains("${LOGSTASH_HOST}", File.ReadAllText(beat.Configuration["/usr/share/filebeat/filebeat.yml"].Source));
		Assert.Contains("${ES_HOSTS}", File.ReadAllText(collector.Configuration["/usr/share/logstash/pipeline/logstash.conf"].Source));
		Assert.Equal(Path.Combine(_root, "trust.pem"), collector.Configuration["/usr/share/logstash/config/ca.crt"].Source);
		Assert.Equal(Assert.Single(beat.Plan.Mounts, mount => mount.Shared).Source, Assert.Single(services[4].Plan.Mounts, mount => mount.Shared).Source);
	}

	[Fact]
	public void FilebeatCanUseAnElasticsearchOutputWithoutLogstash()
	{
		var configuration = this.Write("direct.yml", "output.elasticsearch.hosts: ['${ES_HOSTS}']");
		var input = this.Write("input.container", """
			name=demo
			version=1.0
			source=.
			[filebeat]
			settings=logstash=;elasticsearch=search
			file!/usr/share/filebeat/filebeat.yml=direct.yml
			[search]
			template=elasticsearch
			settings=password=secret;port=none
			""");
		var draft = new ContainerBundleBuilder(new RejectRunner()).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var reader = ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true))[0];

		Assert.Equal(["search"], reader.Plan.Dependencies);
		Assert.Equal("https://search:9200", reader.Environment["ES_HOSTS"]);
		Assert.Empty(reader.Environment["LOGSTASH_HOST"]);
		Assert.Equal(configuration, Assert.Single(reader.Configuration).Value.Source);
	}

	[Fact]
	public void PipelineOverrideReplacesOnlyTheMatchingTemplateFile()
	{
		var pipeline = this.Write("custom.conf", "input {}");
		var manifest = this.Create("elasticsearch", "logstash");
		manifest.Components[1]["file!/usr/share/logstash/pipeline/logstash.conf"] = "./custom.conf";
		var logstash = ServicePlanner.Prepare(manifest)[1];
		Assert.Equal(pipeline, Assert.Single(logstash.Configuration).Value.Source);
	}

	[Theory]
	[InlineData("canal-server", "v1.1.8", 11111)]
	[InlineData("xxl-job-admin", "3.5.0", 8080)]
	[InlineData("zipkin", "3.6.1", 9411)]
	[InlineData("kibana", "9.6.0", 5601)]
	[InlineData("logstash", "9.6.0", 5044)]
	[InlineData("filebeat", "9.6.0", 0)]
	public void InfrastructureTemplatesDeclareVerifiedImagesAndPorts(string template, string tag, int port)
	{
		var manifest = this.Create(template);
		var component = manifest.Components[0];
		var service = TemplateCatalog.Read(component, manifest);
		Assert.Equal(tag, service.Plan.Image.SourceTag);
		Assert.NotEmpty(service.Plan.Health.Test);
		Assert.Equal(port, service.Plan.Ports.SingleOrDefault(mapping => mapping.Host > 0)?.Host ?? 0);
		manifest["architecture"] = "arm64";

		if(template == "xxl-job-admin")
			Assert.Equal(3, Assert.Throws<ContainerizationException>(() => TemplateCatalog.Read(component, manifest)).Code);
		else
			Assert.Equal(tag, TemplateCatalog.Read(component, manifest).Plan.Image.SourceTag);
	}
}
