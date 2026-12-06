# LingFan.Media.Interop

Shared native-interop helpers used by every COM-based part of the library. Right now that means one thing done well: reading COM vtable slots without reflection.

## What it is

`ComVTable` is the single implementation of vtable slot dispatch in the repository. Windows backends (Media Foundation, WASAPI, DirectComposition, DXGI/D3D11) and Android audio (OpenSL ES) all call it instead of hand-rolling pointer arithmetic, so the slot convention cannot drift between modules.

Two conventions are supported and the caller must pick one explicitly:

- **Relative slots** — `Get<T>()` / `GetMethodPointer()`. Index `0` is the first method after the three `IUnknown` entries, so the absolute slot is `3 + index`. Used for standard COM interfaces.
- **Absolute slots** — `GetAbsolute<T>()` / `ReadSlot()`. Index `0` is `QueryInterface`, `1` is `AddRef`, `2` is `Release`. Used for bases described in absolute terms (D3D11/DXGI) and for interfaces with no `IUnknown` prefix (OpenSL ES).

## How to use it

There is nothing to register — it is a static utility.

```csharp
// Standard COM interface: slot 3 in the vtable is the first custom method.
var getBuffer = ComVTable.Get<GetBufferDelegate>(comPtr, slotIndex: 0);

// D3D11-style base: slot numbers are already absolute.
var createTexture = ComVTable.GetAbsolute<CreateTextureDelegate>(devicePtr, absoluteSlot: 5);
```

Delegates must be annotated with `[UnmanagedFunctionPointer(CallingConvention.Winapi)]`.

## Design notes

- **One copy, on purpose.** Duplicated slot arithmetic is how vtable indices silently diverge and calls land on the wrong method.
- **AOT compatible.** `Marshal.GetDelegateForFunctionPointer<T>` is a runtime marshalling API with no reflection walk, so it works under NativeAOT.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for how the native layers fit together.
