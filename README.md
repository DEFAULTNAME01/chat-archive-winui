# ChatGPT 对话归档

一个面向 Windows 11 22H2 或更高版本的 x64 本地应用，基于 WinUI 3 磨砂玻璃示例工程。

## 使用便携版

1. 如果手头有便携版 ZIP，解压后运行其中的 ChatArchive.exe。也可以从下面的 Visual Studio 解决方案构建并启动。
2. 点击「选择 ZIP」，选择从 ChatGPT 下载的数据导出 ZIP。
3. 点击「选择文件夹」，指定归档位置，然后点击「开始归档」。
4. 点击「打开归档文件夹」，从「索引.md」浏览对话。可以把整个归档文件夹移到其他位置，索引和附件链接使用相对路径。

每次转换会生成一个带时间的新目录。目录中的「对话」按会话保存 UTF-8 Markdown 文件，并保留标题、日期、用户消息、ChatGPT 回复和原有的 Markdown 格式。可匹配的文件会复制到「附件」，常见图片以 Markdown 图片链接引用。转换在本机完成。

应用读取 ZIP 中的 conversations.json、conversations-000.json 等编号分片，也支持包含单个 Conversations__….zip 的外层导出包。每段会话沿当前分支导出。编辑或重新生成前的分支、隐藏消息及工具内部消息会省略。缺少消息映射的记录会跳过，并在索引中注明所在分片。附件取自同一个对话 ZIP，无法匹配的引用会在归档中标记。仅包含 chat.html 的导出包需要重新导出为包含对话 JSON 的 ZIP。

[OpenAI 帮助中心 · 导出 ChatGPT 数据](https://help.openai.com/en/articles/7260999-exporting-your-chatgpt-history-and-data)

## 从源码构建

使用 Visual Studio 2026 打开 ChatArchive.sln，选择 x64，构建并运行。开发环境需要 .NET 10 SDK、Windows SDK 和 WinUI 应用程序开发工作负载。发布便携版时，使用 Visual Studio 自带的 MSBuild 运行 Publish 目标。应用右上角的设置可切换 Acrylic、Mica 和 Desktop Acrylic Thin。

## 许可证

项目源码按 [MIT 许可证](LICENSE) 发布。窗口材质基于作者的 GlassDemo 示例，使用 Windows App SDK 的 Acrylic 和 Mica API。运行时及 NuGet 依赖的条款见 [LICENSES](LICENSES)。
