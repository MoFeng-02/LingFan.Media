import { hilog } from '@kit.PerformanceAnalysisKit';
import { fileIo } from '@kit.CoreFileKit';
import { image } from '@kit.ImageKit';
import { BusinessError } from '@kit.BasicServicesKit';
import probe from 'libohosprobe.so';
import { CapsResult, FrameData } from 'libohosprobe.so';

// 探针页：解码帧经共享 RGBA 缓冲 + PixelMap 渲染到 Image 组件（纯 ArkUI 上屏）。
// 素材随 HAP rawfile 打包，启动时拷入沙箱 files；runWindow 启动解码，轮询 frame() 渲染。
@Entry
@Component
struct Index {
  @State status: string = 'starting...';
  @State report: string = '';
  @State pm: image.PixelMap | undefined = undefined;
  private started: boolean = false;
  private pollTimer: number = -1;
  private lastSeq: number = 0;

  aboutToAppear(): void {
    const platform: number = probe.platform();
    hilog.info(0x0000, 'LingFanProbe', 'platform=%{public}d', platform);
    const hwVideo: CapsResult = probe.caps('video/avc', 0);
    const swVideo: CapsResult = probe.caps('video/avc', 1);
    hilog.info(0x0000, 'LingFanProbe', 'CAPS video hw=%{public}d/%{public}s sw=%{public}d/%{public}s',
      hwVideo.code, hwVideo.name, swVideo.code, swVideo.name);
    const filesDir: string = this.getUIContext().getHostContext()!.filesDir;
    const dumpCode: number = probe.capsDump(filesDir);
    hilog.info(0x0000, 'LingFanProbe', 'capsDump code=%{public}d dir=%{public}s', dumpCode, filesDir);
    const gpuCode: number = probe.gpuProbe(filesDir);
    hilog.info(0x0000, 'LingFanProbe', 'gpuProbe code=%{public}d', gpuCode);
    this.start();
  }

  aboutToDisappear(): void {
    if (this.pollTimer >= 0) clearInterval(this.pollTimer);
  }

  private async start(): Promise<void> {
    if (this.started) return;
    this.started = true;
    const filesDir: string = this.getUIContext().getHostContext()!.filesDir;
    const path: string = filesDir + '/m1.mp4';
    try {
      let needCopy: boolean = false;
      try {
        needCopy = fileIo.statSync(path).size === 0;
      } catch (e) {
        needCopy = true;
      }
      if (needCopy) {
        const data: Uint8Array = await this.getUIContext().getHostContext()!.resourceManager.getRawFileContent('m1.mp4');
        const file = fileIo.openSync(path, fileIo.OpenMode.CREATE | fileIo.OpenMode.WRITE_ONLY);
        fileIo.writeSync(file.fd, data.buffer as ArrayBuffer);
        fileIo.closeSync(file);
      }
    } catch (e) {
      hilog.error(0x0000, 'LingFanProbe', 'material stage failed: %{public}s', JSON.stringify(e));
    }
    // useSurface=0：解码帧入共享 RGBA 缓冲，ArkTS PixelMap 渲染（不触碰 NativeWindow）。
    const code: number = probe.runWindow(path, 120, 0);
    this.status = 'playing (run=' + code + ')';
    this.pollTimer = setInterval(() => {
      const f: FrameData | null = probe.frame();
      if (f === null) {
        if (this.lastSeq === 0) hilog.info(0x0000, 'LingFanProbe', 'frame()=null (poll)');
      } else if (f.seq !== this.lastSeq) {
        if (this.lastSeq === 0) {
          hilog.info(0x0000, 'LingFanProbe', 'first frame seq=%{public}d w=%{public}d h=%{public}d keys=%{public}s bufType=%{public}s',
            f.seq, f.w, f.h, Object.keys(f).join(','), typeof f.buf);
        }
        this.lastSeq = f.seq;
        try {
          // external ArrayBuffer 不被 createPixelMapSync 接受：拷贝到独立缓冲。
          const copy: ArrayBuffer = new ArrayBuffer(f.buf.byteLength);
          new Uint8Array(copy).set(new Uint8Array(f.buf));
          const opts: image.InitializationOptions = {
            size: { width: f.w, height: f.h },
            // 传入缓冲是 RGBA 字节序；InitializationOptions 的 srcPixelFormat 缺省为 BGRA_8888，
            // 不显式声明会把 R/B 通道互换（肤色偏蓝紫）。
            srcPixelFormat: image.PixelMapFormat.RGBA_8888,
            pixelFormat: image.PixelMapFormat.RGBA_8888,
            editable: false
          };
          const newPm: image.PixelMap = image.createPixelMapSync(copy, opts);
          const old: image.PixelMap | undefined = this.pm;
          this.pm = newPm;
          if (old !== undefined) old.release();
          if (f.seq <= 2) {
            const rb: ArrayBuffer = new ArrayBuffer(16);
            newPm.readPixelsToBufferSync(rb);
            const px: Uint8Array = new Uint8Array(rb);
            hilog.info(0x0000, 'LingFanProbe', 'pm set seq=%{public}d w=%{public}d h=%{public}d px0=%{public}d,%{public}d,%{public}d,%{public}d',
              f.seq, f.w, f.h, px[0], px[1], px[2], px[3]);
          }
        } catch (e) {
          const err = e as BusinessError;
          hilog.error(0x0000, 'LingFanProbe', 'pixelmap failed code=%{public}d msg=%{public}s', err.code, err.message);
        }
      }
      const r: string = probe.lastReport();
      if (r.length > 0 && r.indexOf('VERDICT') >= 0) {
        this.report = r;
        clearInterval(this.pollTimer);
        this.pollTimer = -1;
        this.status = r.indexOf('VERDICT PASS') >= 0 ? 'PLAYBACK PASS' : 'PLAYBACK DONE (see report)';
        hilog.info(0x0000, 'LingFanProbe', 'final report:\n%{public}s', r);
      }
    }, 33);
  }

  build() {
    Column({ space: 8 }) {
      Text('LingFan OHOS Playback Probe')
        .fontSize(18)
        .fontWeight(FontWeight.Bold)
      Text(this.status)
        .fontSize(14)
      if (this.pm !== undefined) {
        Image(this.pm)
          .objectFit(ImageFit.Contain)
          .width('100%')
          .layoutWeight(1)
      } else {
        Column()
          .width('100%')
          .layoutWeight(1)
          .backgroundColor('#202020')
      }
      Scroll() {
        Text(this.report)
          .fontSize(10)
          .fontFamily('monospace')
      }
      .height(100)
      .width('100%')
    }
    .width('100%')
    .height('100%')
    .padding(12)
  }
}
