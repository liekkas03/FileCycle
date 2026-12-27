# FileCycle · 设计和验收清单

[Storage Sense](https://support.microsoft.com/en-gb/windows/experience/storage-filemanagement/manage-drive-space-with-storage-sense) 支持按时间清理下载内容和回收站。[DropIt](https://www.dropitproject.com/) 允许把筛选条件与移动等动作关联。下载的安装包可以短留，正在审批的 PDF 要延期，误处理的压缩包要找得回。FileCycle 将时间条件与用户决策分开。首次发现开始计时，提前 72 小时列入提醒。明确选择后才移动，清理区无倒计时删除。历史以原位置、目标与指纹为恢复依据。

1. Core 负责规则与到期计算、增量目录索引、文件身份与流式比较。SQLite 保存设置、快照、校验缓存和移动日志。
2. 文件事务单独处理预览、重验、冲突、跨卷复制与重启核对。中断有歧义时保留所有副本。
3. WPF ViewModel 组织视图、筛选及可取消后台工作。托盘负责提醒，监控异常后重新核对。
4. 用隔离夹具验收规则顺序、修改时间与发现时间、硬链接、锁定、路径、冲突、跨卷失败与恢复。
5. 用真实窗口核对选择目录、规则、提醒、预览、移动和撤销。生成万级及十万级文件，记录扫描时间、内存和 Dispatcher 心跳。
6. Release 构建与测试、离线自包含包、安装及卸载方案、说明和本地证据。结果另见 REPORT.md。
