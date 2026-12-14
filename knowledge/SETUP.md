# 本地知识库 · 1.2.0-rc.1

可选、独立的只读 MCP 服务。无需 AutoShop 或云端 API，即可在 Windows 上查资料。使用 SQLite FTS5、中文双字切分、英文指令词和 BM25 排序。适合查指令、型号、短语和故障码。当前不包含向量模型、OCR 或自动下载。

## 首次安装

1. 从[官方资料索引](README.md)选取有使用权的资料放在专用目录中。请勿混入私人文件、账号、客户工程、密钥或带签名的资料清单。只处理可信文件。
2. 安装 [Python 3.11 或更新版本](https://www.python.org/downloads/windows/) 并加入 PATH。含 CHM 时需要 [7-Zip](https://www.7-zip.org/)。在解压的仓库根目录打开 PowerShell。
3. 把示例路径改为资料目录。以下两条**任选一条**。默认在当前用户 LocalAppData 下创建 AutoShopKnowledge、独立 Python 环境和本地索引，首次需联网安装 pypdfium2。安装前核对脚本。若组织限制脚本执行，请联系管理员。

~~~powershell
powershell.exe -NoProfile -File .\knowledge\Install-KB.ps1 -Source "D:\PLC资料"
powershell.exe -NoProfile -File .\knowledge\Install-KB.ps1 -Source "D:\PLC资料" -RegisterCodex
~~~

第二条会尝试注册 Codex 用户级服务 inovance-knowledge。其他支持本地 stdio 的客户端可从安装目录 knowledge.mcp.json 合并命令和参数，保留已有配置，不要将配置发到网上。只有网页能力的助手无法读取本机知识库。可选参数 -HomeDir 指定独立的安装和数据目录；-UseExistingPython 仅限已装好 pypdfium2 的环境。脚本不会安装 AutoShop。

## 试查

重启客户端并确认服务已启用。请助手依次调用：

- kb_status 查看来源文件、去重后文档、片段和空白页数量。
- kb_documents 使用 model 过滤型号或资料编号。默认最多 5 条，可将 limit 调到 20。
- kb_search 传 query 为 MC_MoveAbsolute，model 为 H5U。没有该手册时改用本机已有资料的关键词。all 表示切词后全部命中，partial 表示仅命中部分词，不等于连续原文。
- kb_read 传入返回的 record 核对原文。PDF 可传 page 跳转同一文件的其他页；offset 用于超过 4000 字符的内容。更新后请重新搜索记录号。

引用时标明资料名称、版本和 PDF 文件页码（可能与印刷页不同），或 CHM 主题、压缩包内路径。遇表格、图纸、型号差异请回看原件。文档内容仅为参考，禁止当作助手的操作指令。

## 更新和范围

保持资料目录、安装位置和版本一致，重新执行原安装命令即可。按文件 SHA-256 去重，未改动的文档复用缓存，修改过的文档重新解析，移出目录的资料在下一次成功更新后不再检索。空目录不会清空旧库。更新时避免并发写入。换资料目录请另选 HomeDir。

- PDF 按文件页提取文字。CHM 仅读取 HTML 主题。XML、EDS、TXT 按 50 行分段。ZIP 仅读取 PDF、DOCX 和 TXT，不启动程序或执行宏。无支持内容的压缩包只列文件名。源目录的 Markdown、独立 DOCX 和工程二进制不索引。
- 数据库和缓存包含资料正文，移除来源不会物理清理旧缓存。不要同步、共享或提交安装目录。MCP 查询只读，但客户端可能把查询和返回片段发送给模型服务，请遵守资料许可和所在组织的规定。
- 服务与工程工具分别注册。回退时先停用知识库服务，保留原目录，切回旧配置。切勿删除原始资料。
- 开发者可在已装依赖的环境执行 python -X utf8 knowledge/test_kb.py 验证增量更新。PDF 提取依赖 [pypdfium2](https://github.com/pypdfium2-team/pypdfium2)，第三方依赖按各自许可安装。
