export const run: (path: string, timeoutSeconds?: number) => number;
export const attach: (xcomponent: object) => number;
export const runWindow: (path: string, timeoutSeconds?: number, useSurface?: number) => number;
export const lastReport: () => string;
export const platform: () => number;
export const caps: (mime: string, category: number) => CapsResult;
export const capsDump: (dir: string) => number;
export const gpuProbe: (dir: string) => number;
export const vulkanSurface: (dir: string) => number;
export const frame: () => FrameData | null;
export const lastError: () => string;

export interface CapsResult {
  code: number;
  name: string;
}

export interface FrameData {
  buf: ArrayBuffer;
  w: number;
  h: number;
  seq: number;
}