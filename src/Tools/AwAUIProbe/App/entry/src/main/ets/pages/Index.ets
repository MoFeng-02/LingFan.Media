import awaui from 'libawaui_ohos.so';
import { fileIo } from '@kit.CoreFileKit';

// AwAUI 探针 XComponent 宿主页面：启动时把 rawfile 的 m1.mp4 拷入沙箱供 LingFan 播放，随后由 AwAUI 渲染视频视口。
@Entry
@Component
struct Index {
  aboutToAppear(): void {
    this.stageMedia();
  }

  private async stageMedia(): Promise<void> {
    try {
      const ctx = this.getUIContext().getHostContext()!;
      const path: string = ctx.filesDir + '/m1.mp4';
      let needCopy: boolean = false;
      try {
        needCopy = fileIo.statSync(path).size === 0;
      } catch (e) {
        needCopy = true;
      }
      if (needCopy) {
        const data: Uint8Array = await ctx.resourceManager.getRawFileContent('m1.mp4');
        const file = fileIo.openSync(path, fileIo.OpenMode.CREATE | fileIo.OpenMode.WRITE_ONLY);
        fileIo.writeSync(file.fd, data.buffer as ArrayBuffer);
        fileIo.closeSync(file);
      }
    } catch (e) {
      console.error(`AwAUIProbe media stage failed: ${JSON.stringify(e)}`);
    }
  }

  onBackPress(): boolean {
    return awaui.handleBackPress();
  }

  build() {
    Stack() {
      XComponent({
        id: 'awaui_surface',
        type: XComponentType.SURFACE,
        libraryname: 'awaui_ohos'
      })
        .width('100%')
        .height('100%')
        .focusable(true)
        .defaultFocus(true)
    }
    .width('100%')
    .height('100%')
    .backgroundColor('#0F172A')
  }
}
