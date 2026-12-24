# 版权与第三方声明

本项目的原创代码和文档（含 v0.1.1）按 [MIT](LICENSE) 授权。项目名称与标识不授予商标权。图标 audio_without_borders_icon_v3.png 及其转换文件 App/AWB.ico 由 KZKRN 提供，保留版权，允许随本项目源码、构建版本和衍生版本复制和再分发。单独用作其他产品标识须另获许可。

## 运行时组件

- [NAudio 3.4.0](https://github.com/naudio/NAudio) 包括 Core、Midi、Wasapi 和 WinMM。
- [System.Numerics.Tensors 9.0.0](https://www.nuget.org/packages/System.Numerics.Tensors/9.0.0)。
- 自包含包包含 [.NET 与 Windows Desktop Runtime](https://github.com/dotnet/runtime)。请保留随发行包提供的 NOTICE.txt 及运行库第三方声明。

以下 MIT 条款适用于上述组件中按 MIT 授权的部分，组件各自附带的其他许可继续有效。

MIT License

Copyright (c) Mark Heath 2026

Copyright (c) Microsoft Corporation. All rights reserved.

Copyright (c) .NET Foundation and Contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

## 构建与参考

xUnit 用于测试，WiX Toolset 用于生成安装包。参考实现见 [架构文档](ARCHITECTURE.md)。本项目独立开发，与 Microsoft、Mouse Without Borders 及其他参考项目无隶属或官方合作关系。各商标归相应权利人所有。
