import UIAbility from '@ohos.app.ability.UIAbility';
import AbilityConstant from '@ohos.app.ability.AbilityConstant';
import ConfigurationConstant from '@ohos.app.ability.ConfigurationConstant';
import { Configuration } from '@ohos.app.ability.Configuration';
import Want from '@ohos.app.ability.Want';
import window from '@ohos.window';
import display from '@ohos.display';
import deviceInfo from '@ohos.deviceInfo';
import awaui from 'libawaui_ohos.so';

const LIFECYCLE_ACTIVE = 1;
const LIFECYCLE_BACKGROUND = 3;
const LIFECYCLE_FOREGROUND = 4;

const DEVICE_PHONE = 0;
const DEVICE_TABLET = 1;
const DEVICE_TWO_IN_ONE = 2;
const DEVICE_WEARABLE = 3;
const DEVICE_TV = 4;

function mapDeviceType(type: string): number {
  const lower = (type ?? '').toLowerCase();
  if (lower === '2in1' || lower === 'pc' || lower === 'desktop') return DEVICE_TWO_IN_ONE;
  if (lower === 'tablet') return DEVICE_TABLET;
  if (lower === 'wearable' || lower === 'litewearable') return DEVICE_WEARABLE;
  if (lower === 'tv') return DEVICE_TV;
  return DEVICE_PHONE;
}

// AwAUIHarmonyApp Stage 模型宿主 Ability
export default class EntryAbility extends UIAbility {
  private lastKeyboardHeightPx: number = 0;
  private lastTopPx: number = 0;
  private lastBottomPx: number = 0;
  private lastLeftPx: number = 0;
  private lastRightPx: number = 0;

  onCreate(_want: Want, _launchParam: AbilityConstant.LaunchParam): void {
    try {
      const defaultDisplay = display.getDefaultDisplaySync();
      awaui.setDensity(defaultDisplay.densityPixels > 0 ? defaultDisplay.densityPixels : 3.0);
    } catch {
      awaui.setDensity(3.0);
    }

    awaui.notifyDeviceType(mapDeviceType(deviceInfo.deviceType));
    this.syncConfiguration(this.context.config);
  }

  onConfigurationUpdate(newConfig: Configuration): void {
    this.syncConfiguration(newConfig);
  }

  private syncConfiguration(config: Configuration | undefined): void {
    if (!config) return;
    const prefersDark = config.colorMode === ConfigurationConstant.ColorMode.COLOR_MODE_DARK;
    const fontScale = typeof config.fontSizeScale === 'number' && config.fontSizeScale > 0
      ? config.fontSizeScale
      : 1.0;
    awaui.notifyConfigChanged(prefersDark, fontScale);
  }

  onWindowStageCreate(windowStage: window.WindowStage): void {
    windowStage.loadContent('pages/Index', () => {
      windowStage.getMainWindow().then((mainWin: window.Window) => {
        try {
          mainWin.setWindowLayoutFullScreen(true);
          mainWin.setWindowSystemBarProperties({
            statusBarContentColor: '#FFFFFF',
            navigationBarContentColor: '#FFFFFF'
          });
        } catch {
        }

        const updateAvoidArea = () => {
          try {
            const sys = mainWin.getWindowAvoidArea(window.AvoidAreaType.TYPE_SYSTEM);
            const nav = mainWin.getWindowAvoidArea(window.AvoidAreaType.TYPE_NAVIGATION_INDICATOR);
            this.lastLeftPx = Math.max(sys.leftRect.width, nav.leftRect.width);
            this.lastTopPx = Math.max(sys.topRect.height, nav.topRect.height);
            this.lastRightPx = Math.max(sys.rightRect.width, nav.rightRect.width);
            this.lastBottomPx = Math.max(sys.bottomRect.height, nav.bottomRect.height);
            awaui.notifySafeArea(
              this.lastLeftPx,
              this.lastTopPx,
              this.lastRightPx,
              this.lastBottomPx,
              this.lastKeyboardHeightPx
            );
          } catch {
          }
        };

        updateAvoidArea();
        try {
          mainWin.on('avoidAreaChange', () => updateAvoidArea());
          mainWin.on('keyboardHeightChange', (heightPx: number) => {
            this.lastKeyboardHeightPx = heightPx;
            awaui.notifySafeArea(
              this.lastLeftPx,
              this.lastTopPx,
              this.lastRightPx,
              this.lastBottomPx,
              this.lastKeyboardHeightPx
            );
          });
        } catch {
        }
      });
    });
  }

  onForeground(): void {
    awaui.notifyLifecycle(LIFECYCLE_FOREGROUND);
    awaui.notifyLifecycle(LIFECYCLE_ACTIVE);
  }

  onBackground(): void {
    awaui.notifyLifecycle(LIFECYCLE_BACKGROUND);
  }

  onMemoryLevel(level: AbilityConstant.MemoryLevel): void {
    awaui.notifyMemoryLevel(level as number);
  }
}
