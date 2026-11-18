Option Explicit
Dim taskShell, taskFs, taskRoot, taskCache, taskEnv, taskFolder
Set taskShell = CreateObject("WScript.Shell")
Set taskFs = CreateObject("Scripting.FileSystemObject")
taskRoot = taskFs.GetParentFolderName(WScript.ScriptFullName)
taskCache = taskFs.BuildPath(taskRoot, "cache")
If Not taskFs.FolderExists(taskCache) Then taskFs.CreateFolder taskCache
For Each taskFolder In Array("tmp", "runtime-bundles")
  If Not taskFs.FolderExists(taskFs.BuildPath(taskCache, taskFolder)) Then taskFs.CreateFolder taskFs.BuildPath(taskCache, taskFolder)
Next
Set taskEnv = taskShell.Environment("PROCESS")
taskEnv("TEMP") = taskFs.BuildPath(taskCache, "tmp")
taskEnv("TMP") = taskFs.BuildPath(taskCache, "tmp")
taskEnv("DOTNET_BUNDLE_EXTRACT_BASE_DIR") = taskFs.BuildPath(taskCache, "runtime-bundles")
taskShell.CurrentDirectory = taskRoot
taskShell.Run Chr(34) & taskFs.BuildPath(taskRoot, "app\WeChatReplyAssistant.exe") & Chr(34), 1, False
