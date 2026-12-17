/*
 *   _____                                ______
 *  /_   /  ____  ____  ____  _________  / __/ /_
 *    / /  / __ \/ __ \/ __ \/ ___/ __ \/ /_/ __/
 *   / /__/ /_/ / / / / /_/ /\_ \/ /_/ / __/ /_
 *  /____/\____/_/ /_/\__  /____/\____/_/  \__/
 *                   /____/
 *
 * Authors:
 *   钟峰(Popeye Zhong) <zongsoft@qq.com>
 *
 * Copyright (c) Zongsoft Studio. All rights reserved.
 * The above copyright notice and this permission notice shall be included in all
 * AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
 *
 *
 * Licensed under the MIT License (see LICENSE).
 */

using System;
using System.Net;
using System.Linq;
using System.Collections.Generic;

namespace Zongsoft.Tools.Containerizer.Protocol;

partial class ContainerBundle
{
	#region 绑定校验
	private static void ValidateWeb(ServicePlan service, IReadOnlyDictionary<string, ServicePlan> services)
	{
		var sites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		if(service.Ports.Where(port => port.Name != null).GroupBy(port => port.Name, StringComparer.Ordinal).Any(group => group.Count() > 1))
			throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);

		foreach(var site in service.Web)
		{
			if(site.Application == null || !services.TryGetValue(site.Application, out var application) || !OwnsApplication(application))
				throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);
			if(string.IsNullOrWhiteSpace(site.Name) || !sites.Add(site.Application + "/" + site.Name))
				throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);
			if(!HasValidListeners(site))
				throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);

			ValidateListeners(site, application);
		}

		if(service.Kind == "ingress")
		{
			foreach(var group in service.Web.SelectMany(site => site.Bindings).GroupBy(binding => (binding.Protocol, binding.Address, binding.Port)))
			{
				if(group.Count(binding => binding.IsDefault) != 1 ||
				   group.Count(binding => binding.IsExplicitDefault) > 1 ||
				   group.Any(binding => binding.IsExplicitDefault && !binding.IsDefault) ||
				   group.Select(binding => binding.Scheme).Distinct().Count() != 1 ||
				   group.Select(binding => binding.Publication).Distinct().Count() != 1)
					throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);
			}
		}

		void ValidateListeners(ServicePlan.WebSite site, ServicePlan application)
		{
			foreach(var binding in site.Bindings)
			{
				if(IsInvalidAddress(binding))
					throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);

				var declared = application.Bindings.FirstOrDefault(item => item.Id == binding.Binding && item.Owner == "nginx");
				var endpoint = declared?.Endpoints.FirstOrDefault(item => item.Id == binding.Endpoint);

				if(IsEndpointMismatch(endpoint, binding))
					throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);

				if(binding.Publication == null)
					continue;

				if(IsInvalidPublication(site, binding))
					throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);

				if(IsUnpairedIPv6(site, binding))
					throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);
			}

			static bool IsInvalidAddress(ServicePlan.WebSite.BindingInfo binding)
			{
				return binding.Scheme is not ("http" or "https") || binding.Protocol is not ("tcp" or "udp") ||
					binding.Protocol == "udp" && binding.Scheme != "https" || !IPAddress.TryParse(binding.Address, out _) || binding.Port is < 1 or > 65535;
			}

			static bool IsEndpointMismatch(ServicePlan.Binding.Endpoint endpoint, ServicePlan.WebSite.BindingInfo binding)
			{
				return endpoint == null ||
					endpoint.Scheme != binding.Scheme ||
					endpoint.Host != binding.Address ||
					endpoint.Port != binding.Port ||
					!endpoint.Transports.Contains(binding.Protocol);
			}

			bool IsInvalidPublication(ServicePlan.WebSite site, ServicePlan.WebSite.BindingInfo binding)
			{
				return binding.Protocol == "tcp" && site.ProbeHosts.Count == 0 || binding.Address is not ("0.0.0.0" or "::") ||
					!service.Ports.Any(port =>
						port.Name == binding.Publication && port.Container == binding.Port && port.Protocol == binding.Protocol &&
							port.Bindings.Any(reference => reference.Application == site.Application && reference.Binding == binding.Binding && reference.Endpoint == binding.Endpoint));
			}

			static bool IsUnpairedIPv6(ServicePlan.WebSite site, ServicePlan.WebSite.BindingInfo binding)
			{
				return binding.Address == "::" && !site.Bindings.Any(ipv4 =>
					ipv4.Address == "0.0.0.0" && ipv4.Protocol == binding.Protocol && ipv4.Port == binding.Port && ipv4.Scheme == binding.Scheme &&
					ipv4.Publication == binding.Publication && ipv4.IsDefault == binding.IsDefault && ipv4.IsExplicitDefault == binding.IsExplicitDefault);
			}
		}

		bool OwnsApplication(ServicePlan application) => application.Kind == "application" && service.Kind switch
		{
			"application" => application == service,
			"ingress" => service.Dependencies.Contains(application.Id),
			_ => false,
		};

		static bool HasValidListeners(ServicePlan.WebSite site)
		{
			return site.Bindings.Count > 0 &&
				!site.ProbeHosts.Any(host => Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Contains('*')) &&
				!site.Bindings.GroupBy(binding => (binding.Protocol, binding.Address, binding.Port)).Any(group => group.Count() > 1);
		}
	}

	private static void ValidateServiceStructure(ServicePlan service)
	{
		if(service?.Image == null || service.Dependencies == null || service.Mounts == null || service.Mounts.Contains(null) ||
			service.Bindings == null || service.Ports == null || service.Web == null ||
			service.Bindings.Any(IsInvalidBinding) || service.Ports.Any(IsInvalidPort) || service.Web.Any(IsInvalidSite))
			throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);

		static bool IsInvalidBinding(ServicePlan.Binding binding) =>
			binding == null || binding.Aliases == null || binding.Endpoints == null || binding.Connections == null ||
			binding.Endpoints.Any(endpoint => endpoint == null || endpoint.Protocols == null || endpoint.Transports == null) ||
			binding.Connections.Any(connection => connection == null);
		static bool IsInvalidPort(ServicePlan.PortMapping port) =>
			port == null || port.Bindings == null || port.Bindings.Any(reference => reference == null);
		static bool IsInvalidSite(ServicePlan.WebSite site) =>
			site == null || site.Hosts == null || site.ProbeHosts == null || site.Bindings == null || site.Bindings.Any(binding => binding == null);
	}

	private static void ValidateBindings(ServicePlan service, IReadOnlyDictionary<string, ServicePlan> services, IReadOnlySet<(string Application, string Binding)> publications)
	{
		if(service.Kind != "application" && service.Bindings.Count > 0 ||
			service.Bindings.GroupBy(binding => binding.Id, StringComparer.Ordinal).Any(group => group.Count() != 1))
			throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);

		ValidateDeclarations();
		ValidatePublications();

		void ValidateDeclarations()
		{
			foreach(var binding in service.Bindings)
			{
				if(IsInvalidBinding(binding))
					throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);

				foreach(var endpoint in binding.Endpoints)
				{
					if(IsInvalidEndpoint(endpoint))
						throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);
				}

				foreach(var connection in binding.Connections)
				{
					var original = binding.Endpoints.FirstOrDefault(endpoint => endpoint.Id == connection.Endpoint);
					var selected = binding.Endpoints.FirstOrDefault(endpoint => endpoint.Id == connection.SelectedEndpoint);

					if(IsInvalidConnection(binding, connection, original, selected))
						throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);
				}

				if(IsInvalidPublication(binding, publications.Contains((service.Id, binding.Id))))
					throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);
			}
		}

		void ValidatePublications()
		{
			foreach(var port in service.Ports)
			{
				if(service.Kind is "application" or "ingress" && port.Bindings.Count == 0 ||
					port.Bindings.GroupBy(reference => (reference.Application, reference.Binding, reference.Endpoint)).Any(group => group.Count() != 1))
					throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);

				foreach(var reference in port.Bindings)
				{
					if(reference.Application == null || !services.TryGetValue(reference.Application, out var application) || application.Kind != "application")
						throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);

					var binding = application.Bindings.FirstOrDefault(item => item.Id == reference.Binding);
					var endpoint = binding?.Endpoints.FirstOrDefault(item => item.Id == reference.Endpoint);

					if(IsInvalidReference(application, binding, endpoint, port))
						throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);
				}
			}
		}

		static bool IsInvalidBinding(ServicePlan.Binding binding)
		{
			return !GetHashRegex().IsMatch(binding.Id ?? "") || binding.Owner is not ("application" or "nginx") ||
				binding.Publication is not ("auto" or "none" or "explicit") ||
				binding.Endpoints.Count == 0 || binding.Endpoints.GroupBy(endpoint => endpoint.Id, StringComparer.Ordinal).Any(group => group.Count() != 1) ||
				binding.IsProxied != (binding.Connections.Count > 0);
		}

		static bool IsInvalidEndpoint(ServicePlan.Binding.Endpoint endpoint)
		{
			return !GetHashRegex().IsMatch(endpoint.Id ?? "") || string.IsNullOrEmpty(endpoint.Scheme) ||
				Uri.CheckHostName(endpoint.Host) == UriHostNameType.Unknown || endpoint.Port is < 1 or > 65535 ||
				endpoint.Path == null || !endpoint.Path.StartsWith('/') ||
				endpoint.Transports.Any(transport => transport is not ("tcp" or "udp"));
		}

		bool IsInvalidConnection(ServicePlan.Binding binding, ServicePlan.Binding.Connection connection, ServicePlan.Binding.Endpoint original, ServicePlan.Binding.Endpoint selected)
		{
			return binding.Owner != "application" || original == null || selected == null || selected.Host != "0.0.0.0" ||
				selected.Scheme != original.Scheme || selected.Path != original.Path || connection.Host != service.Id || connection.Port != selected.Port ||
				!selected.Transports.Contains("tcp") || !selected.Protocols.Contains(connection.Protocol);
		}

		static bool IsInvalidPublication(ServicePlan.Binding binding, bool published) => binding.Publication switch
		{
			"none" => published,
			"explicit" => !published,
			"auto" when !binding.IsProxied => !published,
			"auto" when binding.Owner == "application" => published,
			_ => false,
		};

		bool IsInvalidReference(ServicePlan application, ServicePlan.Binding binding, ServicePlan.Binding.Endpoint endpoint, ServicePlan.PortMapping port)
		{
			return endpoint == null || endpoint.Port != port.Container || !endpoint.Transports.Contains(port.Protocol) ||
				service.Kind == "application" && (application != service || binding.Owner != "application" || endpoint.Host != "0.0.0.0") ||
				service.Kind == "ingress" && (binding.Owner != "nginx" || !service.Dependencies.Contains(application.Id)) ||
				service.Kind == "infrastructure";
		}
	}
	#endregion
}
