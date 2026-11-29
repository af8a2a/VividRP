# StockingSlab 首轮压力样例

在 Unity 打开 [StockingPressureLookDev](../../Samples/FabricLookDev/StockingPressureLookDev.unity)，显示 Game View。通过 `VividRP > Fabric > Stocking Pressure Tests` 切换，**无需进入 Play Mode**。建议用 16:9 查看，并在相同分辨率下对照。测试场景从 StockingLookDev 复制棚灯、相机和棚景，引用同一套固定曝光 Volume；原场景和 Shader 不会被重建。

| 组 | 菜单 | 看什么 |
| --- | --- | --- |
| 01 · 超薄裸感 | `5D Front`、`10D Front`、`Bare Front`，以及对应的 `Oblique` | 同一位置左、中、右是浅、中、深三种底色。固定正视或斜视机位，在 5D、10D 和独立 SkinSlab 裸肤参考之间切换。看圆面到底色是否保留、掠射侧染色是否更重，以及高光是否仍像织物。裸肤参考配平了皮肤颜色、粗糙度、IOR 和 SSS 参数，不是 StockingSlab 的“0D”。 |
| 02 · 局部密度 | `20D Rest`、`20D Uniform Stretch`、`20D Knee and Cuff Density` | 同一个腿模机位。先比材质级 Stretch `0 ↔ 1`，再比较 Stretch 为 `0` 的有图／无图。局部密度图 R 恒为 0，G 在膝部偏低、袜口偏高，预期分别比基准更透／更实，过渡连续。这里没有自动应变或布料变形。 |
| 03 · 细网袜 | `Fishnet Near`、`Fishnet Far`、`Run Fishnet Sweep` | 左边是程序化菱格，右边是线性、带 mipmap 的等频 R 遮罩，均覆盖在 15D 底袜上。Sweep 用约 5 秒从近拉远，再用约 3 秒做远景横移；可用 `Stop Fishnet Sweep` 中止。原尺寸观察网格、斜边以及高光里的摩尔纹或闪烁；近远截图只能验证静态，不能证明时间稳定。 |

第 03 组比较两条完整的图案路径，不是纯滤波对照：程序化图案也扰动法线，而纹理 R 只控制遮盖；两侧的位置和实际入射光角也不同。两条路径都不会打出能看到背景或改变轮廓的真孔。

`Build and Open Scene` 会重新生成该测试场景的 `PressureCases` 层级和 `StockingPressureAssets` 下的 14 个材质、2 张遮罩。想保留自定义改动请先副本另存。测试材质关闭了程序化微针织，以免混淆这三组要测的变量。
