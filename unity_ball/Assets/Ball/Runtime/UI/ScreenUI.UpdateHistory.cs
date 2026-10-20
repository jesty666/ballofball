using UnityEngine;
using UnityEngine.UI;

namespace Ball.Runtime
{
    public sealed partial class ScreenUI
    {
        private sealed class UpdateHistoryEntry
        {
            public readonly string Version,Title,Notes;
            public UpdateHistoryEntry(string version,string title,string notes)
            {Version=version;Title=title;Notes=notes;}
        }
        // Player-facing release notes, newest first. Keep experimental models
        // and development-only validation details out of the shipped history.
        private static readonly UpdateHistoryEntry[] UpdateHistory={
            new UpdateHistoryEntry("1.0.53","控制设置与退出确认",
                "· 控制设置页支持上下滚动，摇杆延迟、灵敏度、透明度和全屏触控范围立即保存。\n· 昵称支持 [#RRGGBB]颜色标记，局内球上名称和排行榜同步显示颜色。\n· 主页和对局内按返回键弹出退出确认，避免误触退出。"),
            new UpdateHistoryEntry("1.0.52","吐球视野防抖",
                "· 优化吐球、吃回孢子时因积分与体积反复变化引起的轻微视野抖动。\n· 平滑小幅体积变化对取景的影响，保留正常移动的直接跟随；分身、合球与复活仍及时更新视野。"),
            new UpdateHistoryEntry("1.0.51","方向箭头与训练营优化",
                "· 训练营添加的球球可按正常规则吞噬较小的玩家分身，并获得对应积分；新添加的球仍从600积分开始。\n· 修复分身交叉吐球时方向箭头偶尔闪烁、突然反向的问题。\n· 箭头与吐球统一目标点计算，保留摇杆幅度，每颗分身独立平滑转向并限制转速。"),
            new UpdateHistoryEntry("1.0.50","训练营与语音优化",
                "· 训练营新增「添加球球」按钮，每次生成一颗可吞噬的600积分练习球，可连续添加。\n· 音效设置新增麦克风输入、语音播放音量滑条，支持0～200%调整并自动保存。\n· 安卓录音接入可用的语音降噪与回声消除，录音期间静音游戏音效，减少外放串音。\n· 修复观战大视野时远处内容被裁剪的问题。\n· 自由模式新增互关好友的屏幕边缘方向角标，显示好友昵称，进入视野后自动隐藏。\n· 同步局内相机与摇杆操作优化。"),
            new UpdateHistoryEntry("1.0.49","局内排行榜积分显示",
                "· 排行榜名称后显示玩家或队伍对应的总积分。\n· 团战排行榜括号内容改为队伍总积分，排名顺序保持不变。"),
            new UpdateHistoryEntry("1.0.48","视野与摇杆手感优化",
                "· 调整局内视野跟随和缩放，减少额外镜头阻尼，让小球与分身的取景更接近官方普通模式。\n· 优化摇杆拖动死区、响应速度和点按停止判定，减少重新拉动摇杆时方向箭头短暂消失。\n· 减少没有变化的重复控制指令，同时保留联网控制状态心跳。"),
            new UpdateHistoryEntry("1.0.47","抹茶孢子配色与人机优化",
                "· 修复抹茶狍子的灰白色显示，恢复黄绿色并保留高光，魔法屋预览与局内孢子颜色一致。\n· 自由模式仅少量人机短时追击附近较小的真人，拉开距离或遇到危险就会放弃。\n· 自由模式人机不主动分身攻击，并保留偶尔主动送球的行为。"),
            new UpdateHistoryEntry("1.0.46","王者专属抹茶狍子",
                "· 新增王者专属孢子「抹茶狍子」，达到王者或超神段位后自动解锁，可在魔法屋装备。\n· 孢子图片随安装包内置，首次使用无需下载资源包。\n· 优化轮盘回拉经过死区时的持续控制，保留高灵敏度下轻点松手停球。"),
            new UpdateHistoryEntry("1.0.45","轮盘与留言页优化",
                "· 修复高灵敏度下轮盘轻点无法停球的问题，短按松手即可停止。\n· 重新设计个人资料留言页，优化留言卡片、作者标识、点赞和分页布局。"),
            new UpdateHistoryEntry("1.0.44","留言与观战消息",
                "· 个人资料新增留言页，支持滚动、分页、点赞；留言作者和资料主人均可删除。\n· 观战底部新增发送信息，只发给被观战玩家；顶部彩色横幅显示10秒后淡出。\n· 留言和观战消息加入5秒发送间隔，减少重复发送；重连不重播过期观战消息。\n· 优化小球时的相机视野，移除额外的最小缩放限制，分身散开仍保持完整可见。\n· 同步控制设置布局优化与吐出孢子按需扩容，支持超过原有1024颗的数量。"),
            new UpdateHistoryEntry("1.0.43","控制设置与吐球优化",
                "· 摇杆灵敏度和响应速度改为百分比滑动条，新增按下或抬起分身设置。\n· 修复控制设置的行重叠、底部越界和选项文字换行，扩大滑动条触控区域。\n· 吐出孢子改为按需扩容，支持超过原有1024颗的数量，并修复扩容后的显示边界问题。"),
            new UpdateHistoryEntry("1.0.42","轮盘操作优化",
                "· 更新轮盘输入逻辑，优化摇杆按下、拖动阈值、松开处理和方向映射。\n· 修复点击麦克风或设置可能中断移动的问题。\n· 训练营开局、复活及重置体重均为1500积分。"),
            new UpdateHistoryEntry("1.0.41","操作优化",
                "· 训练营开局、复活及重置总积分调整为1500。\n· 修复点击麦克风误触摇杆停球的问题。\n· 联机对局打开和关闭设置保留当前移动方向，仍可通过摇杆主动停球。"),
            new UpdateHistoryEntry("1.0.40","离线训练营",
                "· 主页新增训练营，无需登录和联网即可单机练习，地图只有自己。\n· 初始与重置总积分为2500，保留菜豆和刺球，可练习分身、吐球和合球。\n· 重置体重保留分身数量并恢复总积分；清空分身将当前积分收回一颗球。\n· 训练营提供直接退出按钮，不计入在线战绩、段位或奖励。"),
            new UpdateHistoryEntry("1.0.39","吐球显示修复",
                "· 修复靠近自己吐出的孢子时，画面像推着孢子走的问题。\n· 孢子显示位置与原有运动轨迹保持一致，移除额外的位置推离。\n· 保留孢子皮肤和球体遮挡层级，吞噬后正常消失。"),
            new UpdateHistoryEntry("1.0.38","操作手感与分身优化",
                "· 分身按球的出生顺序处理，修复槽位复用后新球可能优先分身的问题。\n· 新增摇杆灵敏度、响应速度、箭头转向速度和合球动画设置。\n· 摇杆加入中心死区，重拉时保留方向箭头，并限制箭头转向速度。\n· 自由模式人机以游荡发育为主，取消主动追击和分身攻击，降低新手对局压力。\n· 优化新生孢子的显示，减少贴近球体时的瞬间穿插。\n· 修复自由模式人机攻击后有效存档可能恢复失败的问题。"),
            new UpdateHistoryEntry("1.0.37","自由模式与结算优化",
                "· 自由模式结算榜单重新排版，统一圆角、行高和分页布局。\n· 结算榜单新增真人关注按钮，自己和人机不显示关注操作。\n· 降低自由模式人机的追击与攻击强度，加入偶尔失误和送球行为。\n· 修复主动退出自由模式后，重新观战时真人数量可能仍包含已退出玩家的问题。"),
            new UpdateHistoryEntry("1.0.36","团战个人皮肤",
                "· 团战组队页去掉右上角两个邀请按钮，通过空位＋邀请好友。\n· 设置的其他页新增团战个人皮肤开关，默认关闭。\n· 开启后仅自己看到自己的个人皮肤，其他玩家仍看到队伍皮肤。\n· 不改变队友、敌人或观战目标的皮肤。"),
            new UpdateHistoryEntry("1.0.35","主页 UDP 延迟",
                "· 主页服务器延迟改为实际游戏 UDP 端口的往返时间。\n· 地址查询和界面等待不计入延迟，UDP 超时不使用 HTTP 数值替代。\n· 切后台、离开主页或更换服务器时停止旧检测，返回后重新测量。"),
            new UpdateHistoryEntry("1.0.34","长按吐球加快",
                "· 长按吐球间隔由120毫秒调整为80毫秒。\n· 持续按住80毫秒后开始连续吐球，客户端预测与服务器同步调整。\n· 单击吐球门槛与计数窗口保持不变。"),
            new UpdateHistoryEntry("1.0.33","单击吐球节奏调整",
                "· 单击吐球独立计时，超过60毫秒才可再次触发，并限制连续点击次数。\n· 短点按会保留到输入发送，减少快速点击漏吐。\n· 重复网络请求只执行一次，长按继续使用现有节奏。"),
            new UpdateHistoryEntry("1.0.32","段位展示样式调整",
                "· 关系页段位使用白色名称、完整徽章与亮黄星／暗星横排。\n· 罗马数字与段位名分开，段位列加宽并统一左对齐。\n· 超神显示阶数、一颗黄星和数字星数，升星规则保持不变。\n· 保留本地孢子快速启动与已有资源。"),
            new UpdateHistoryEntry("1.0.31","本地孢子快速启动",
                "· 已下载的孢子直接复用，不再每次扫描六千多张图片。\n· 版本检查改为后台进行，网络慢不再拖住本地资源启动。\n· 图片按需校验，异常分包单独修复；魔法屋资源管理仍可完整校验。\n· 升级保留已下载资源，无需重新下载整套资源。"),
            new UpdateHistoryEntry("1.0.30","孢子收藏库与赛季新界面",
                "· 段位图鉴、星豆钱包、赛季奖励和晋升弹窗全新布局。\n· 新增6,194款静态孢子，总收藏6,265款，扩展图片通过GitCode分包下载。\n· 启动页显示资源下载、校验进度，支持重试和缓存启动。\n· 魔法屋支持搜索、风格筛选、价格排序和分页，60款可成就免费兑换。\n· 原有孢子、装备和星豆永久保留。"),
            new UpdateHistoryEntry("1.0.29","星豆商店与每月赛季",
                "· 修复段位徽章被裁切，按青铜2星、白银3星等配置显示完整星级。\n· 超神新增1～10段，10段后星数继续累计，使用文字显示。\n· 每月15日北京时间重置段位，按赛季最高段位发星豆奖励。\n· 完成匹配对局可获得60～160星豆，魔法屋新增18款星豆兑换孢子。\n· 已有孢子、星豆余额永久保留，结算可查看本局所得星豆。"),
            new UpdateHistoryEntry("1.0.28","段位徽章与星级展示",
                "· 青铜到超神新增对应的段位徽章与亮、暗星星。\n· 主页、关系、排行、资料、邀请及升段弹窗统一段位显示。\n· 沿用现有五颗星、小段位和超神累计星数规则。"),
            new UpdateHistoryEntry("1.0.27","自定义布局拖动范围修复",
                "· 分身、吐球可向上拖到屏幕边缘，不再限制在下半区。\n· 编辑工具栏收紧到左上方，避免遮挡右侧操作按钮。\n· 保存、重开与对局沿用新位置，并按按钮大小保持完整可见。"),
            new UpdateHistoryEntry("1.0.26","关系动态与主页入口调整",
                "· 修复关系按钮的新粉丝数字角标被遮挡。\n· 联网大厅移至主页左侧，替换聊天入口。\n· 本轮昵称上限调整为 14 字。\n· 关系页新增最近名次、离线时长和久别回归动态。"),
            new UpdateHistoryEntry("1.0.25","游戏内检查与下载更新",
                "· 主页自动检查新版本，关于页面可手动检查更新。\n· 新增更新内容弹窗、下载进度与安装包校验。\n· 支持通过 GitCode 发布新版本和管理更新配置。"),
            new UpdateHistoryEntry("1.0.24","主页资料与粉丝提醒",
                "· 头像、账号和段位整合为紧凑的圆角资料卡。\n· 新粉丝提醒按文字自动调整宽度，圆角更柔和，整体向左收拢。"),
            new UpdateHistoryEntry("1.0.23","更新记录上线",
                "· 主页右上角新增更新记录入口。\n· 支持上下滑动查看最近版本的改动。"),
            new UpdateHistoryEntry("1.0.22","观战与队伍语音",
                "· 观战底部新增退出观战按钮，自由模式仍可直接加入比赛。\n· 团战语音按队伍广播，各队发言互不占用；观战者可收听所看队伍。\n· 自由模式继续全局语音广播。"),
            new UpdateHistoryEntry("1.0.21","精简操作界面",
                "· 设置预览和自定义布局去掉轮盘图标下方的文字。\n· 三个操作图标下方不再重复显示名称。"),
            new UpdateHistoryEntry("1.0.20","更自由的按键大小",
                "· 轮盘最大尺寸提高到 300，分身和吐球按钮提高到 240。\n· 去掉分身、吐球图标下方的文字，保留原有布局和默认大小。"),
            new UpdateHistoryEntry("1.0.19","麦克风位置调整",
                "· 麦克风和提示文字整体上移，靠近积分栏。\n· 提示文字保持与按钮居中对齐。"),
            new UpdateHistoryEntry("1.0.18","语音横幅与箭头外观",
                "· 语音播放横幅改为圆角，图标与名字整体居中。\n· 方向箭头改为宽翼、弧形底边的柔和蓝色样式。"),
            new UpdateHistoryEntry("1.0.17","局内信息更清晰",
                "· 语音实际播放时才显示麦克风和昵称，播完自动收起。\n· 大球名字增加字号上限，自己的球新增轮盘方向箭头。\n· 团战只有同队的队名前缀显示绿色，其他队伍显示白色。"),
            new UpdateHistoryEntry("1.0.16","按段位匹配人机强度",
                "· 新团战对局按队伍最高段位决定人机强度，移除手动强度选择。\n· 钻石、大师为中级，王者、超神为高级，其余段位为低级。"),
            new UpdateHistoryEntry("1.0.15","团战人机行为优化",
                "· 优化人机发育、追击和团队协作。\n· 真人队伍中的人机继续提供资源支援，送球后自行发育。"),
            new UpdateHistoryEntry("1.0.14","帧率选项调整",
                "· 默认 60 帧，可选择 60、120、144 帧，移除 30、90 帧选项。\n· 实际帧率取决于设备刷新率与运行状态。"),
            new UpdateHistoryEntry("1.0.13","观战大厅上线",
                "· 主页电视入口可按全部、自由、团战查看正在对局的玩家。\n· 支持查看个人资料、观战所选玩家和换一批。")
        };

        private void AddHomeUpdateHistory()
        {
            var button=HomeButton(homeLayout,"更新记录",1324,50,52,52,ShowUpdateHistory,Color.clear);
            homeFit.Place(button.GetComponent<RectTransform>(),new Vector2(1324,-50),1,0);
            button.GetComponentInChildren<Text>().gameObject.SetActive(false);
            var icon=new GameObject("HomeUpdateHistoryIcon",typeof(RectTransform),typeof(UpdateHistoryGraphic));
            icon.transform.SetParent(button.transform,false);icon.GetComponent<RectTransform>().sizeDelta=new Vector2(36,36);
            var graphic=icon.GetComponent<UpdateHistoryGraphic>();graphic.color=HomeInk;graphic.raycastTarget=false;
        }
        public void ShowUpdateHistory()
        {
            float width=Mathf.Min(1000,page.rect.width-44),height=Mathf.Min(660,page.rect.height-32);
            var panel=HomeModal("更新记录",height,width);panel.name="UpdateHistoryDialog";
            Label(panel,"球 · 当前版本 "+Application.version+" · 最新在上",new Vector2(0,height*.5f-82),new Vector2(width-150,24),18,HomeInk);
            var viewport=Box(panel,"UpdateHistoryViewport",new Vector2(-8,-34),new Vector2(width-88,height-154),Color.clear);
            viewport.gameObject.AddComponent<RectMask2D>();
            var content=new GameObject("UpdateHistoryContent",typeof(RectTransform)).GetComponent<RectTransform>();content.SetParent(viewport,false);
            content.anchorMin=new Vector2(0,1);content.anchorMax=Vector2.one;content.pivot=new Vector2(.5f,1);content.anchoredPosition=Vector2.zero;
            float cardWidth=width-96,y=4;
            foreach(var entry in UpdateHistory)
            {
                var card=Box(content,"UpdateEntry_"+entry.Version,Vector2.zero,new Vector2(cardWidth,100),new Color(.86f,.93f,.76f,.75f));
                card.anchorMin=card.anchorMax=new Vector2(.5f,1);SettingsPanel.Round(card.GetComponent<Image>());card.GetComponent<Image>().raycastTarget=false;
                var heading=Label(card,"<b>"+entry.Version+"</b>   "+entry.Title,Vector2.zero,new Vector2(cardWidth-44,34),24,HomeInk);
                heading.alignment=TextAnchor.MiddleLeft;Anchor(heading.rectTransform,new Vector2(.5f,1),new Vector2(0,-33));
                var notes=Label(card,entry.Notes,Vector2.zero,new Vector2(cardWidth-44,0),20,HomeInk);
                notes.alignment=TextAnchor.UpperLeft;notes.lineSpacing=1.2f;notes.verticalOverflow=VerticalWrapMode.Overflow;notes.supportRichText=false;
                float bodyHeight=Mathf.Ceil(notes.preferredHeight);
                notes.rectTransform.pivot=new Vector2(.5f,1);notes.rectTransform.sizeDelta=new Vector2(cardWidth-44,bodyHeight);
                Anchor(notes.rectTransform,new Vector2(.5f,1),new Vector2(0,-60));
                float cardHeight=bodyHeight+80;card.sizeDelta=new Vector2(cardWidth,cardHeight);card.anchoredPosition=new Vector2(0,-y-cardHeight*.5f);
                y+=cardHeight+14;
            }
            content.sizeDelta=new Vector2(0,y);
            var scroll=viewport.gameObject.AddComponent<ScrollRect>();scroll.viewport=viewport;scroll.content=content;
            scroll.horizontal=false;scroll.vertical=true;scroll.movementType=ScrollRect.MovementType.Clamped;scroll.scrollSensitivity=38;scroll.decelerationRate=.12f;
            var barRect=Box(panel,"UpdateHistoryScrollbar",new Vector2(width*.5f-26,-34),new Vector2(8,height-154),new Color(.32f,.44f,.27f,.12f));
            SettingsPanel.Round(barRect.GetComponent<Image>());
            var handle=Box(barRect,"Handle",Vector2.zero,Vector2.zero,new Color(.42f,.66f,.34f,.8f));SettingsPanel.Round(handle.GetComponent<Image>());
            var bar=barRect.gameObject.AddComponent<Scrollbar>();bar.direction=Scrollbar.Direction.BottomToTop;bar.handleRect=handle;bar.targetGraphic=handle.GetComponent<Image>();
            scroll.verticalScrollbar=bar;scroll.verticalScrollbarVisibility=ScrollRect.ScrollbarVisibility.AutoHide;
            Label(panel,"上下滑动查看历史更新",new Vector2(0,-height*.5f+21),new Vector2(width-100,24),16,new Color(.47f,.57f,.38f));
            scroll.verticalNormalizedPosition=1;
        }
    }
}
