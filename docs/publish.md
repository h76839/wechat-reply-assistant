# 上传到 GitHub

仓库已初始化，并准备了 `main` 分支。登录 GitHub 后创建一个**空仓库**，从页面复制仓库地址。若使用命令行，在本文件所在仓库的根目录执行：

```powershell
git status
git remote add origin https://github.com/YOUR-ACCOUNT/YOUR-REPOSITORY.git
git push -u origin main
```

把示例地址换成你的仓库地址。如果已经定义了 `origin`，可用 `git remote -v` 核对地址。也可用 GitHub Desktop 添加本地仓库后发布。

查看待提交内容可用 `git ls-files`。发布时只需要 Git 跟踪的源码、脚本和文档。配置、密钥、诊断报告及构建产物由 `.gitignore` 排除。

目前未指定对外授权条款。若要授予他人使用、修改或分发的许可，可由权利人选择并添加许可证后再公开发布。
