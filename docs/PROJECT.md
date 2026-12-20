# PROJECT.md — ShareMouse

تطبيق WinForms/VB.NET لمشاركة الفأرة ولوحة المفاتيح بين حاسوبين على LAN، مع مزامنة حافظة ونقل ملفات، وميزة جديدة لنقل الملفات بالسحب والإفلات بين الشاشتين.

## المستخدمون
- مستخدم يملك حاسوباً أساسياً (Sender) وحاسوباً يتم التحكم به (Receiver).

## قائمة الميزات
- مشاركة الماوس/اللوحة عبر `Wire.Port` — **done**.
- مزامنة الحافظة ثنائية الاتجاه — **done**.
- نقل ملفات ثنائي الاتجاه عبر واجهة البرنامج — **done**.
- نقل ملفات بالسحب بين الشاشتين — **done (المنطق + selftest؛ تجربة ثنائية الجهاز pending)**.

## نطاق غير مغطى
- ملفات OLE الافتراضية، الإفلات في تطبيقات مُرفعة دون رفع ShareMouse (UIPI)، نقل عبر الإنترنت.

## مكان الكود
- `ShareMouseApp/Protocol.vb`، `DragTransport.vb`، `DragBridge.vb`، `DragDropHost.vb`، `EdgeCatcher.vb`، `DragProgressForm.vb`، `Native.vb`، `SenderEngine.vb`، `ReceiverEngine.vb`، `Form1.vb`، `UiParts.vb`.
