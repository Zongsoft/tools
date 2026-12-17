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
using System.Linq;
using System.Text.RegularExpressions;

using Zongsoft.Common;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

internal static partial class ImageReference
{
	public static string GetRepository(string image)
	{
		if(string.IsNullOrWhiteSpace(image) || image.StartsWith('-') || image.Any(char.IsWhiteSpace))
			throw new ContainerizationException(2, Properties.Resources.Engine_8_Message);

		var value = image.Split('@')[0];
		var colon = value.LastIndexOf(':');

		if(colon > value.LastIndexOf('/'))
			value = value[..colon];

		if(!value.Contains('/'))
			value = $"docker.io/library/{value}";
		else if(!value.Split('/')[0].Contains('.') && !value.Split('/')[0].Contains(':') && !value.StartsWith("localhost/", StringComparison.Ordinal))
			value = $"docker.io/{value}";

		return value;
	}

	public static ImagePlan ParseApplication(string image)
	{
		if(image?.StartsWith("sha256:", StringComparison.Ordinal) == true)
		{
			if(!TryParseDigest(image, out _))
				throw new ContainerizationException(2, Properties.Resources.Engine_8_Message);

			return new() { Id = image, SourceReference = image };
		}

		var repository = GetRepository(image);
		ValidateRepository(repository);

		var parts = image.Split('@', 2);
		var colon = parts[0].LastIndexOf(':');
		var tagged = colon > parts[0].LastIndexOf('/');

		if(parts.Length > 1)
		{
			if(tagged || !TryParseDigest(parts[1], out _))
				throw new ContainerizationException(2, Properties.Resources.Engine_8_Message);

			return new() { Repository = repository, Digest = parts[1], SourceReference = image };
		}

		var tag = tagged ? image[(colon + 1)..] : "latest";
		ValidateTag(tag);
		return new() { Repository = repository, SourceTag = tag, SourceReference = tagged ? image : $"{image}:{tag}" };
	}

	public static bool IsValidTag(string value) => value != null && GetTagRegex().IsMatch(value);

	public static void ValidateTag(string value)
	{
		if(!IsValidTag(value))
			throw new ContainerizationException(2, Properties.Resources.Engine_8_Message);
	}

	public static void ValidateRepository(string value)
	{
		if(value == null || GetRepository(value) != value || !GetRepositoryRegex().IsMatch(value))
			throw new ContainerizationException(2, Properties.Resources.Engine_8_Message);
	}

	internal static bool TryParseDigest(string text, out Checksum checksum)
	{
		checksum = default;
		if(text?.StartsWith("sha256:", StringComparison.Ordinal) != true)
			return false;

		try
		{
			// Core handles algorithm/hex validation; OCI references require the canonical lowercase form.
			if(Checksum.TryParse(text, out var value) && !value.IsEmpty && text == value.ToString().ToLowerInvariant())
			{
				checksum = value;
				return true;
			}
		}
		catch(FormatException) { } // Core TryParse can throw for malformed hexadecimal input.

		return false;
	}

	[GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$")]
	private static partial Regex GetTagRegex();
	[GeneratedRegex(@"^[a-z0-9][a-z0-9.-]*(?::[0-9]+)?/[a-z0-9]+(?:[._-]+[a-z0-9]+)*(?:/[a-z0-9]+(?:[._-]+[a-z0-9]+)*)*$")]
	private static partial Regex GetRepositoryRegex();
}
