using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using MathPaperGenerator.GeometryEditor;

namespace MathPaperGenerator.Editor;

/// <summary>几何图的维度。</summary>
public enum GeometryDimension
{
    /// <summary>平面几何（2D）。**枚举值为 0 是刻意的**：老工程的 JSON 里没有这个字段，缺失即 2D。</summary>
    TwoD = 0,

    /// <summary>立体几何（3D）。</summary>
    ThreeD = 1,
}

/// <summary>
/// 几何编辑数据快照：保存几何对象、坐标系、函数的副本，用于双击重新编辑
/// </summary>
public class GeometryEditData
{
    /// <summary>
    /// JSON 序列化选项（<see cref="GeoObject"/> 通过 <c>[JsonDerivedType]</c> 支持多态；允许 Infinity/NaN）。
    ///
    /// <para>刻意放在"被序列化的类型"上，供工程文件读写（<c>ProjectService</c>）、
    /// 剪贴板与拖放（<c>GeoImageContainer</c>）共用。此前这两处各存了一份内容完全相同的定义，
    /// 一旦有人只改其中一份，就会出现"存得进、粘贴读不出"这类极难定位的问题。</para>
    /// </summary>
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = false,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private List<GeoObject> _objects = new();
    private CoordinateSystem _coord = new();
    private List<FunctionDef> _functions = new();

    /// <summary>
    /// 几何对象列表。
    /// setter 强制把 null 归为空集合：JSON 中写 "Objects": null 会反序列化出 null，
    /// 若不在入口处置换，后续所有 foreach 都会抛 NullReferenceException。
    /// </summary>
    public List<GeoObject> Objects
    {
        get => _objects;
        set => _objects = value ?? new List<GeoObject>();
    }

    /// <summary>坐标系（同样禁止为 null）</summary>
    public CoordinateSystem Coord
    {
        get => _coord;
        set => _coord = value ?? new CoordinateSystem();
    }

    /// <summary>函数列表（同样禁止为 null）</summary>
    public List<FunctionDef> Functions
    {
        get => _functions;
        set => _functions = value ?? new List<FunctionDef>();
    }

    /// <summary>是否使用数学坐标（脚本导入=true，交互式编辑=false）</summary>
    public bool UseMathCoords { get; set; } = false;

    /// <summary>
    /// 维度标记。字段缺失时反序列化为 <see cref="GeometryDimension.TwoD"/>（枚举 0 值），
    /// 因此**老工程与老剪贴板数据会自动按 2D 解析**，无需任何迁移代码。
    /// </summary>
    public GeometryDimension Dimension { get; set; } = GeometryDimension.TwoD;

    /// <summary>
    /// 3D 场景负载（仅 <see cref="GeometryDimension.ThreeD"/> 时有值）。
    ///
    /// <para><b>为什么存成嵌套的 JSON 字符串而不是直接放 <c>Scene3D</c> 对象</b>：
    /// 3D 场景必须开启 <c>ReferenceHandler.Preserve</c> 才能保住"线段/多边形引用点对象"的关系
    /// （否则撤销一次或存盘再开之后，拖动点线段不再跟着动——不报错但功能静默失效）。</para>
    ///
    /// <para>而 <see cref="JsonOptions"/> 是本类型与 2D **共用**的：一旦在这里开启引用保持，
    /// 所有 2D 工程的 JSON 都会平白多出 <c>$id</c> 元数据，改变了既有文件格式。
    /// 因此把 3D 负载单独序列化成字符串（用 <c>Scene3D.JsonOptions</c> 自带的选项），
    /// 既拿到了引用保持，又让 2D 的读写路径**一个字都没变**。</para>
    /// </summary>
    public string? Scene3D { get; set; }
}
