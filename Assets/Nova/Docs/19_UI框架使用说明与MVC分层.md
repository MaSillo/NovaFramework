# UI 框架使用说明与 MVC 分层

## 当前边界

Nova 提供 UIWindowBase、UIManager、UIRoot、UIWindowRelation、UIBind 和可选的 Presenter 约定。框架没有强制的 Presenter 基类，也不会自动把任意窗口重构成严格 MVC。新增界面应把业务状态、视图和交互协调分开，避免窗口类直接访问仓库和网络协议。

## 生命周期

窗口常用钩子包括 OnInit、OnCreate、OnOpen、OnOpenArgsUpdated、OnShow、OnHide、OnClose 和 OnDispose。OnHide 用于可见期订阅和动画暂停，OnClose 用于逻辑会话清理，OnDispose 用于最终释放资源。缓存窗口重新打开时必须刷新参数和 View。

## 推荐结构

Model 保存业务状态和服务结果。View 负责控件引用、显示状态和语义输入。Presenter 或 Controller 订阅事件、调用服务、转换数据并驱动 View。UIWindowBase 作为生命周期宿主创建 Presenter，转发 OpenArgs，并在对应钩子释放订阅、取消异步工作和 AssetBundle 句柄。

## 新增流程

1. 创建 Model、View 组件和 Presenter。
2. 创建 UIWindowBase 派生窗口并声明唯一模块键。
3. 使用 UIBind 标记 Prefab 节点，运行 Nova/UI/Generate UIBind Code。
4. 在 ProjectApplication.Register 注册窗口工厂和关系。
5. 验证显示、参数更新、隐藏、关闭、缓存再次打开和资源释放。
6. 运行 UI Window Flow 自测，并分别记录 Editor、Player 和目标平台结果。

## 已知限制

导航栈、Presenter 自动装配、命令绑定和 MVC 静态检查需要接入方继续实现。SortingOrder 只用于绘制顺序，不应用来推导导航历史。
