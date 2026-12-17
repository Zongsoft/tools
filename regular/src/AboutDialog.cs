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

using System.Reflection;
using System.Windows.Forms;

namespace Zongsoft.Regular;

partial class AboutDialog : Form
{
	#region 构造函数
	public AboutDialog()
	{
		this.InitializeComponent();

		var assembly = typeof(AboutDialog).Assembly;
		lblProductName.Text = assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? string.Empty;
		lblVersion.Text = assembly.GetName().Version?.ToString() ?? string.Empty;
		lblCompanyName.Text = assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company ?? string.Empty;
		txtCopyright.Text = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? string.Empty;
		txtDescription.Text = assembly.GetCustomAttribute<AssemblyDescriptionAttribute>()?.Description ?? string.Empty;
	}
	#endregion
}
