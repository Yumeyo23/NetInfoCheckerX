
<img width="3543" height="1025" alt="查询器X-Banner_看图王" src="https://github.com/user-attachments/assets/39782dbc-4389-4852-99fa-df164e69d337" />

# 网络综合查询器X / NetInfoCheckerX 

Next Generation of [NetInfoChecker](https://github.com/Yumeyo23/NetInfoChecker) By Yumeyo

<img width="3000" height="1875" alt="功能预览261020" src="https://github.com/user-attachments/assets/4163d9cf-fd21-4cae-a0c1-5da533216162" />

大AI时代，当下早已不缺同类软件，缺的是真正顺手、低占用、小而美的软件！不是所有都能立住规矩，部分Vibe程序占用大、越用越烧心、甚至走向收费。

《网络综合查询器X》是由與夢Yumeyo原创开发、基于易语言版《[网络综合查询器](https://github.com/Yumeyo23/NetInfoChecker)》重制、以“小而美”为设计理念的全能向网络工具箱，适合网络爱好者常备日常使用。

> [!CAUTION]
> **本软件主要为中国大陆的中文用户设计. 非中文/中国大陆用户可能无法获得最佳体验.**
> 
> **本项目是个人软件，没有严格的开发、测试流程，介绍、实际功能等可能随时改变，也可能随时停更、停用；软件仅限用于个人学习和测试、研究目的；不得将相关内容用于商业或非法用途，一切后果由用户自负.**
>
> **This software is designed for Chinese-speaking users in mainland China. Non-Chinese/mainland China users may not have the best experience.**

> [!IMPORTANT]
>
> 本项目是非盈利的个人项目，所有内容均为非商业用途，如有用户打赏为自愿捐赠，非项目收费。为~~防API轻易滥用及~~保护软件更新动力，本项目采用**部分开源**：**公开绝大多数测试的核心方法供交流学习，UI 等高原创部分暂时保持不开源**。
>
> **作者不会从本项目主动获取任何利益和用户隐私等不当信息**，作者衷心地向所有API、服务器等提供商表示感谢，程序中已列出用到的所有API。

> [!NOTE]
>
> 由于用到了外部依赖，**部分依赖存在报毒问题**，建议关闭杀毒软件，或加信任后使用，后面介绍有详细的依赖列表
>
> 发布程序使用Obfuscar做基本保护。如对本程序安全问题存在任何疑惑，可自行决定是否使用本项目。

## 下载

- **因个人习惯，GitHub页面更新不是很及时，可+Q群：1013442261，抢先下载最新完整包和DLC，有BUG/建议也可以直接来反馈**
- GitHub请在[release](https://github.com/Yumeyo23/NetInfoCheckerX/releases)下载最新版.
- **软件完全免费、绿色，但用到了一些外部依赖（后面一一列出），release时均为WINRAR自解压文件**
- **既可双击临时运行，也可解压后固定目录运行**。长期使用建议解压后运行，可解锁更多记忆功能
  
## 功能介绍/Wiki

后面有大图

- 查询/记录本机外网IP、地理位置（支持自行编辑需使用的API）
- 修改本机网卡(IPv4/DHCPv6/SLAAC/DNS（v4v6）/MAC地址（需驱动支持）/跃点数/系统代理)
- WLAN热点扫描(信号强度/SSID/BSSID/MAC地址/详细带宽/信道/站点数/信号质量/TPC功率/WPS模式/规范/MU-MIMO/地区/加密/广播名称/广播信息/运行时长/DITM周期/短GI支持/MCS/NSS/LDPC纠错/漫游信标/最低速率/扩展信息/信道统计表/频率柱状图)
- 多出口测试(简洁版/全能版/教育网/SpeedTest.Net)
- NAT类型测试，带详细设置和测试日志供Debug
- NATMAP映射工具GUI
- TCP/UDP/ICMP全协议Ping+/Trace+
- 最大连接数测试
- DNS劫持测试
- DNS解析测速
- DNS出口（泄漏）测试
- UPnP控制台
- IPERF内网测速GUI
- 一键搭建LibreSpeed服务器
- 网速测试(上传/下载)
- 本机配置检测
- 延迟(到骨干网/CS2/国际DNS/Steam数据中心)测试
- UDP游戏延迟模拟测试
- DHCP/PPPoE服务器扫描
- 一键/Renew
- IPv6有效期查询
- 手动查询IP/MAC地址
- 快速跳转控制面板
- 速查剪贴板
- 常用网站一键打开
- 悬浮显示信息等。

**Wiki持续更新中...绝大多数功能已撰写官方Wiki，可在[Wiki](https://github.com/Yumeyo23/NetInfoCheckerX/wiki)查看**

觉得好的话，可以[请我喝杯咖啡](https://github.com/Yumeyo23/NetInfoCheckerX/wiki/%E8%AF%B7%E6%88%91%E5%96%9D%E6%9D%AF%E5%92%96%E5%95%A1-Buy-me-a-coffee)

## 注意
- 本程序是**专业向工具**，非**专业工具**，所有功能均以个人日常需求开发。
- 作者**非计算机/网络相关专业，无编程背景一切皆为兴趣**，只了解易语言，**为重制查询器才开始了解C#，大部分均为AI代替完成**，vibe coding还在发力中（当然设计思路是自己的，也有相当自己完成的部分）。 
- 故代码丑陋，~~想喷的伙计轻点儿(x~~。 初期不乐意开源，还请见谅。欢迎大佬帮助优化
- 本程序架构**C# NET Framework 4.7.2 WinForm窗口程序**，且作者**无任何升/换框架/跨平台欲望**
- 感谢陪伴awa

## 灵感/致谢
- NAT类型测试灵感源自于[NatTypeTester](https://github.com/HMBSbige/NatTypeTester)(未使用其代码)，并加入了大量的优化功能：例如**显示debug信息、设置端口模式/起手、列出可用网卡+指定IP测试** ~~(其实我也忍不了一个纯NAT测试要100MB)~~
- 本机配置检测，为了开发方便+数据准确，全部使用[图吧工具箱](https://www.tbtool.cn/sdk/index.html)公开的硬件检测SDK (~~包括WMI版和~~C++预览版都有使用，WMI已原生实现).
- iPerf工具来自于最新的[iperf3-win-builds](https://github.com/ar51an/iperf3-win-builds/releases)，受制于技术，只做了设置GUI用于拼接启动代码.
- 感谢程序里使用到的所有API提供商，因为数量太多在此不一一列举，可进入程序查看
- 感谢[IEEE官方MAC地址表](http://standards-oui.ieee.org/oui/oui.csv)，[WireShark提供的MAC地址表](https://www.wireshark.org/download/automated/data/manuf.gz)
- 感谢所有AI教我写程序!!!
- 如有未尽之处，深表歉意，衷心感谢.

## 第三方依赖及许可

程序完整包使用到了以下依赖及NuGet，在此致谢：

| 名字 | 协议 | 备注 |
|---|---|---|
| [图吧工具箱硬件检测引擎](https://www.tbtool.cn/sdk/index.html) | / | 本机配置检测。直接使用图吧官方提供的 C++ 版，未修改；原 WMI 版本已停用，改为自有实现 |
| [iperf3-win-builds](https://github.com/ar51an/iperf3-win-builds/releases) | Apache-2.0 | iPerf3 测速工具，未修改。实际构建可能包含其他第三方组件，相关许可另行适用 |
| [LibreSpeed](https://github.com/librespeed/speedtest) | LGPL-3.0-or-later | LibreSpeed 测速服务。精简部分组件、修改 UI 及数据块大小以符合软件需求 |
| [OpenSpeedTest](https://github.com/openspeedtest/Speed-Test) | MIT | LibreSpeed 开服器 DLC（不附带，可选组件），未修改 |
| [Open.NAT](https://www.nuget.org/packages/Open.NAT/2.1.0) | MIT | UPnP 控制台，NuGet 包直接使用，未修改 |
| [EmbedIO](https://www.nuget.org/packages/EmbedIO) | MIT | LibreSpeed 服务端，NuGet 包直接使用，未修改 |
| [ScottPlot.WinForms](https://www.nuget.org/packages/ScottPlot.WinForms) | MIT | Ping 统计图绘制，NuGet 包直接使用，未修改。 |
| [QRCoder](https://www.nuget.org/packages/QRCoder/)  | MIT | 程序部分功能生成二维码 |
| [IP2Region.Net](https://www.nuget.org/packages/IP2Region.Net/) | Apache-2.0 | 程序内置 IP 地理位置数据库读取功能，用于主窗口、手动查询 IP 和 Trace+；NuGet 包直接使用，未修改   |
| [MaxMind.DB](https://www.nuget.org/packages/MaxMind.DB) | Apache-2.0 | IP 地理位置数据库读取功能，用于主窗口、手动查询 IP 和 Trace+；NuGet 包直接使用，未修改。|
| [DnsClient](https://www.nuget.org/packages/DnsClient/) | Apache-2.0 | DNS 劫持测试，NuGet 包直接使用，未修改 |
| [WinDivert](https://github.com/basil00/WinDivert) | 本项目选择LGPL-3.0 | Trace+ 高精度测试，未修改 |
| [Obfuscar](https://www.nuget.org/packages/Obfuscar) | MIT | 发布时使用混淆器
| [ConfuserEx](https://github.com/mkaring/ConfuserEx) | MIT | 发布时使用混淆器
| [SpeedTest.Net 节点](https://github.com/SukkaW/speedtest-net-servers) | MIT | 多出口测试 SpeedTest.Net 节点列表|
| [IEEE 官方 MAC 地址表](http://standards-oui.ieee.org/oui/oui.csv)、[Wireshark MAC 地址表](https://www.wireshark.org/download/automated/data/manuf.gz) | / | 用于手动查询 MAC 地址，数据文件未修改 |
| [NATMap](https://github.com/heiher/natmap) | MIT | NATMap映射工具GUI |
| [SSH.NET](https://www.nuget.org/packages/SSH.NET) | MIT | 简单SSH/Telnet |
| [MaxMindCN](https://github.com/ljxi/GeoCN)  | / | IP 地理位置数据库 （内置）|
| [IP2Region](https://github.com/lionsoul2014/ip2region)  | Apache-2.0 OR MIT | IP 地理位置数据库 （内置）|
| [Merged-IP-Data](https://github.com/NetworkCats/Merged-IP-Data) | MIT (项目), GeoLite2/IPinfo (CC BY-SA 4.0), DB-IP (CC BY 4.0), Origin ASN (CDLA-Permissive 2.0), OpenProxyDB (CC0 1.0), X4B (MIT), NordVPN | IP 地理位置数据库（仅支持读取，不附带，自行下载） |
| [MaxMindCity](https://github.com/P3TERX/GeoLite.mmdb)  | [类 CC-BY 4.0](https://www.maxmind.com/en/geolite/eula) | IP 地理位置数据库（仅支持读取，不附带，自行下载）|

## 核心功能大图预览

<img width="3000" height="1875" alt="核心功能261020_06##" src="https://github.com/user-attachments/assets/1653ef5e-a636-462a-bd77-8e5d3249cd88" />

<img width="3000" height="1875" alt="核心功能261205_06## png" src="https://github.com/user-attachments/assets/c12f90e7-8aa2-43c3-9f29-53a3a1be817f" />

<img width="3000" height="1875" alt="核心功能260917_07##" src="https://github.com/user-attachments/assets/ba870425-43d4-4b95-9d00-88ac1bd5a84d" />

<img width="3000" height="1875" alt="核心功能260917_08##" src="https://github.com/user-attachments/assets/0a57fcff-aed6-495b-82b2-e561def18dc3" />

<img width="3000" height="1875" alt="核心功能260917_09##" src="https://github.com/user-attachments/assets/71f6ef1e-1ece-4721-8540-09c71f33769a" />

<img width="3000" height="1875" alt="核心功能260917_10##" src="https://github.com/user-attachments/assets/92f32f82-c93f-453e-92e6-f9fb15156048" />

<img width="3000" height="1875" alt="核心功能260917_11##" src="https://github.com/user-attachments/assets/e8e5094f-bf71-461d-bd79-4972414d608e" />


## To do list （重制阶段用，重制完毕后的新功能不计入此列表）

- [x] 国内出口IP, 国外出口/走代理IP  **//25.11.19开工，已完工**

- [x] 本机硬件检测    **//25.11.20完工**

- [x] IPERF测速工具GUI     **//25.11.21完工**

- [x] LibreSpeed服务器     **//26.4.27完工**

- [x] RFC3489/5780NAT测试     **//25.11.22完工**

- [x] TCP/UDP/ICMP Tracert+ (自定义网卡)   **//25.11.22完工**

- [x] 本机所有网卡, 可快速复制IPV6/打开默认网关 **//25.11.28完工**

- [x] 快速Ping/Tracert/Nslookup剪贴板  **//25.11.29完工**

- [x] 一键/Renew [ipcfg/release/renew/flushdns] **//25.11.29完工**

- [x] 快速跳转控制面板  **//25.11.29完工**

- [x] IPV6有效期  **//25.11.29完工**

- [x] WakeOnLan  **//25.12.17完工**

- [x] 修改本机网卡信息  **//25.12.19完工**

- [x] 深/浅色切换  **//25.12.18开工，待完工**

- [x] 记录/读取国内IP/查国内IP记录次数  **//25.12.20完工**

- [x] 自由查询  **//25.12.20完工**

- [x] TCP/UDP/ICMP Ping+ (自定义网卡)  **//25.12.20完工**

- [x] 手动查IP/MAC  **//25.12.21完工**

- [x] DNS劫持测试   **//25.12.24完工**

- [x] Ping延迟测试(全球网测节点/CS完美平台) **//26.1.5完工**

- [x] 悬浮信息时间显示  **//25.12.21开工，待完工**

- [x] 最大连接数测试  **//26.1.7完工**

- [x] UPnP控制台  **//26.1.11完工**

- [x] 子网掩码计算器  **//26.1.30完工**

- [x] 单IP-TCP端口扫描 **//26.1.31完工**

- [x] DNS真选(解析延迟测试) **//26.3.29完工**

- [x] 多出口测试精简版（名站+三大+教育+测漏） **//26.3.13完工**

- [x] 多出口测试教育网 **//26.3.13完工**

- [X] 多出口测试完整版（精简版功能+双栈+UDP+主流延迟）  **//26.4.10完工**

（主界面、多出口、手动查询IP部分需自行编辑欲使用的API配置文件，可在仓库内和Wiki查看）

## NOT TO DO list

- 内网扫描（已有标准答案，个人无需再做）
  1. 很多个人开发的同类软件，默认只能扫ipv4/24，虽然/24最常用，但确实显得比较鸡肋，万一碰到大段或小段还是不能扫. 大多数人做也只是icmp ping，最多加个arp，更进一步就没有了. 也鸡肋.
  2. 该需求已有[Network Scanner](https://www.softperfect.com/products/networkscanner/)这种标杆软件，体积也只有10MB左右，可以扫/8以上的大段+ipv6，可以扫端口、arp、tcp/udp等. **这是有现成的满分答案，我没必要再做**.

## SPECIAL THANKS

<img width="1428" height="751" alt="a1ba475bd2d92a4b345f6fb3be31cd24" src="https://github.com/user-attachments/assets/770e9939-ae70-4c8f-be46-79b971657708" />

## NetInfoChecker (E.ver)  To Do List (C#重制完毕，易语言版本不再维护)

- 国内出口IP, 国外出口/走代理IP //**2024年7月27日**（V1.0 支持CN查询和GFW查询）
- 一键/Renew [ipcfg/release/renew/flushdns] //**2024年7月28日**（V1.1 新增一键ipconfig /release + /renew；flushdns于**2024年11月22日**V4.5a加入）
- 本机所有网卡 //**2024年8月23日**（V2.3 本机查询可一次查看所有网卡）
- 记录/读取国内IP //**2024年8月23日**（V2.1 增加记录IP功能）
- 快速跳转控制面板/常用网站 //**2024年8月30日**（V3.0 A3/A4 增加网维常用网址快速跳转）
- 本机硬件检测 //**2024年8月29日**（V3.0 A2 增加WMI系统配置检测）
- RFC3489/5780NAT测试 //**2024年10月11日**（V4.0 RFC3489上线；RFC5780于**2025年1月28日**V5.0加入）
- IPERF测速工具GUI //**2024年10月13日**（V4.1 增加IPERF局域网测速功能）
- 手动查IP/MAC //**2024年10月13日**（V4.1 增加手动查询IP；MAC查询于**2024年11月22日**V4.5a加入）
- 查国内IP在记录中出现次数 //**2024年11月25日**（V4.6a 查询CN IPV4在记录中出现次数）
- 自由查询 //**2024年12月27日**（V4.94a 自由查询窗口独立并支持深浅色模式）
- 悬浮信息时间显示 //**2024年12月21日**（V4.91a 双击标题栏打开悬浮窗显示系统时间和IP）
- 快速Ping/Tracert/Nslookup剪贴板 //**2024年12月27日**（V4.94a 支持快速ping/tra/nslookup剪贴板）
- IPV6有效期 //**2025年1月5日**（V4.98a 右键本机V6/临时V6查询IPV6地址有效期）
- WakeOnLan //**2025年2月8日**（V5 增加WOL功能）
- 多出口完整版（名站+三大+教育+国内外+测漏+双栈+UDP） //**2025年2月21日**（V5 增加多出口和UDP测试）
- 多出口精简版（名站+三大+教育+国内外+测漏） //**2025年7月26日**（V6.2508.6 增加多出口简洁版）
- 延迟测试[CS完美平台/全球网测骨干节点] //**2025年8月19日**（V7.2509.1 新增CS完美/全球测网延迟测试）
- **项目主体功能全部完成，等待查询器X发布前，进入维护阶段**...
