using Vortice.Direct3D11;

namespace MuMuLink.Core.Render.FrameGen;

/// <summary>
/// 帧生成器统一接口：小黄鸭（Lossless.dll）与内置光流补帧都实现它，
/// D3D11Renderer 只认这个接口，不关心背后是哪种方案。
/// </summary>
public interface IFrameGenerator : IDisposable
{
    /// <summary>每个源帧生成几张中间帧（1=2x，2=3x，3=4x）。</summary>
    int GeneratedFrames { get; }

    /// <summary>历史帧是否已攒够；false 时 GetGeneratedTexture 的结果不可用。</summary>
    bool HistoryReady { get; }

    /// <summary>喂入一张新的全尺寸 RGBA8 源帧，之后 GetGeneratedTexture 是上一帧与它之间的中间帧。</summary>
    void Run(ID3D11Texture2D frameRgba);

    /// <summary>第 index 张中间帧（刚 Run 完有效）。</summary>
    ID3D11Texture2D GetGeneratedTexture(int index);
}
