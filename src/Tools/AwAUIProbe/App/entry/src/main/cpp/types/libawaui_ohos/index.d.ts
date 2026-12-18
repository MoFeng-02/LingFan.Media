export const setDensity: (density: number) => void;
export const notifyDeviceType: (deviceType: number) => void;
export const notifyConfigChanged: (prefersDark: boolean, fontScale: number) => void;
export const notifySafeArea: (leftPx: number, topPx: number, rightPx: number, bottomPx: number, keyboardHeightPx: number) => void;
export const notifyLifecycle: (state: number) => void;
export const notifyMemoryLevel: (level: number) => void;
export const handleBackPress: () => boolean;
export const drainDispatcher: () => number;
