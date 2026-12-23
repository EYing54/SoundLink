package androidx.compose.ui.graphics

// Compile the unmodified phone protocol on a host JVM. The WSS probe checks
// PNG bytes directly. It never invokes Android decoding or Compose rendering.
internal interface ImageBitmap
internal fun android.graphics.Bitmap.asImageBitmap(): ImageBitmap =
    error("This probe does not render Android images.")
