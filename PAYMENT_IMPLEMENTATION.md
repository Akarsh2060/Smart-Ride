# Payment Gateway Implementation Summary

## ✅ Completed Changes

### 1. Database & Models
- **DriverViewModel** — Added `UpiId` (string, max 100) and `QrCodePath` (string, max 300)
- **Payment** table — Already exists with all required fields (AmountCharged, OriginalFare, DiscountAmount, PaymentMethod, Status, TransactionReference, PaidAt)
- **Migration** — `AddDriverUpiAndQr` created (not yet applied to DB)

### 2. Services
- **QrService** — New service that generates UPI QR codes using Google Charts API (no extra NuGet packages)
  - Generates unique QR PNG per driver: `/qr/driver_{id}.png`
  - Uses standard UPI deep-link format: `upi://pay?pa={upiId}&pn={name}&cu=INR`
  - Registered in `Program.cs`

- **OtpService** — Already refactored (hashes OTP instead of plain text storage)

### 3. Controllers

#### DriverController
- Inject `QrService`
- **EditProfile POST** — Saves `UpiId`, auto-regenerates QR when UPI changes
- **CompleteRide** — Now fires `PaymentRequested` SignalR event to passenger with:
  - `tripId`, `amount`, `driverName`, `driverUpiId`, `qrCodePath`
- **GetDriverQr** — API endpoint for passenger to fetch driver's QR info

#### UserController  
- **ConfirmPayment POST** — Creates/updates `Payment` record
  - Accepts: `TripId`, `Method` ("cash"|"upi"), `TransactionRef` (optional UPI ref)
  - Sets payment status to "Paid", saves method & timestamp

### 4. SignalR
- **TripHub** — Added `NotifyPaymentRequested` method

---

## 🚧 TODO: Front-End Updates

### Driver Views

#### `/Views/Driver/EditProfile.cshtml`
**Add after existing fields:**
```html
<div class="section-lbl">Payment Settings</div>
<div class="field">
  <label>UPI ID (for receiving payments)</label>
  <input asp-for="UpiId" placeholder="yourname@upi" />
</div>

@if (!string.IsNullOrEmpty(Model?.QrCodePath))
{
  <div style="text-align:center; margin:16px 0">
    <img src="@Model.QrCodePath" alt="UPI QR" style="width:200px; border-radius:12px; box-shadow:0 4px 12px rgba(0,0,0,.1)"/>
    <div style="margin-top:8px; font-size:.78rem; color:#666">
      Your UPI QR Code — passengers will scan this to pay
    </div>
    <button type="button" onclick="copyQrLink()" style="margin-top:8px; padding:8px 16px; border-radius:8px; background:#f8f8f8; border:1px solid #e0e0e0; font-size:.78rem; cursor:pointer">
      📋 Copy QR Link
    </button>
  </div>
}

<script>
function copyQrLink(){
  var url = window.location.origin + '@Model?.QrCodePath';
  navigator.clipboard.writeText(url).then(()=>alert('QR link copied!'));
}
</script>
```

### Passenger Views

#### `/Views/User/Dashboard.cshtml`
**Replace the `tripStatusUpdate` handler (currently shows star rating modal immediately):**

```javascript
document.addEventListener('PaymentRequested', e => {
  var pd = e.detail;
  
  // Show payment modal BEFORE feedback
  Swal.fire({
    title: 'Complete Payment',
    html: `
      <div style="text-align:center; padding:16px">
        <div style="font-size:2rem; font-weight:700; color:#000; margin-bottom:8px">₹${pd.amount}</div>
        <div style="font-size:.85rem; color:#666; margin-bottom:20px">Pay ${pd.driverName} for this ride</div>
        
        <div style="display:flex; gap:12px; justify-content:center; margin-bottom:20px">
          <button id="btnCash" onclick="selectPaymentMethod('cash')" style="flex:1; padding:14px; border-radius:12px; background:#f8f8f8; border:2px solid #e0e0e0; font-size:.88rem; font-weight:600; cursor:pointer; transition:.2s">
            💵 Cash
          </button>
          <button id="btnUpi" onclick="selectPaymentMethod('upi')" style="flex:1; padding:14px; border-radius:12px; background:#f8f8f8; border:2px solid #e0e0e0; font-size:.88rem; font-weight:600; cursor:pointer; transition:.2s">
            📱 UPI
          </button>
        </div>
        
        <div id="upiSection" style="display:none">
          ${pd.qrCodePath ? `<img src="${pd.qrCodePath}" style="width:220px; border-radius:12px; margin-bottom:12px"/>` : ''}
          <div style="font-size:.82rem; color:#666; margin-bottom:8px">Scan with any UPI app (GPay, PhonePe, Paytm)</div>
          ${pd.driverUpiId ? `<div style="font-weight:600; font-size:.88rem; color:#000; margin-bottom:12px">${pd.driverUpiId}</div>` : ''}
          <input id="upiRef" placeholder="Enter UPI Ref No. (optional)" style="width:100%; padding:10px; border-radius:8px; border:1.5px solid #e0e0e0; font-size:.85rem; margin-bottom:8px"/>
          <button onclick="copyQrLink('${pd.qrCodePath}')" style="padding:8px 16px; border-radius:8px; background:#f0f0f0; border:1px solid #ddd; font-size:.78rem; cursor:pointer">📋 Copy QR Link</button>
        </div>
      </div>
    `,
    showCancelButton: false,
    showConfirmButton: true,
    confirmButtonText: 'Confirm Payment',
    confirmButtonColor: '#000',
    allowOutsideClick: false,
    didOpen: () => {
      window.selectedPaymentMethod = 'cash'; // default
      window.selectPaymentMethod = function(method) {
        window.selectedPaymentMethod = method;
        document.getElementById('btnCash').style.borderColor = method === 'cash' ? '#000' : '#e0e0e0';
        document.getElementById('btnCash').style.background = method === 'cash' ? '#000' : '#f8f8f8';
        document.getElementById('btnCash').style.color = method === 'cash' ? '#fff' : '#000';
        document.getElementById('btnUpi').style.borderColor = method === 'upi' ? '#000' : '#e0e0e0';
        document.getElementById('btnUpi').style.background = method === 'upi' ? '#000' : '#f8f8f8';
        document.getElementById('btnUpi').style.color = method === 'upi' ? '#fff' : '#000';
        document.getElementById('upiSection').style.display = method === 'upi' ? 'block' : 'none';
      };
    },
    preConfirm: () => {
      var method = window.selectedPaymentMethod;
      var ref = method === 'upi' ? document.getElementById('upiRef').value.trim() : null;
      return fetch('/User/ConfirmPayment', {
        method: 'POST',
        headers: {'Content-Type': 'application/json'},
        body: JSON.stringify({ tripId: pd.tripId, method: method, transactionRef: ref })
      }).then(r => r.json()).then(res => {
        if (!res.success) throw new Error(res.message || 'Payment failed');
      });
    }
  }).then(() => {
    // NOW show feedback/rating modal
    Swal.fire({
      title: 'You reached your destination!',
      html: '<p>How was your ride?</p><div id="starRatingContainer" style="font-size:2.5rem; color:#f59e0b; cursor:pointer"><i class="bi bi-star rate-star" data-val="1"></i><i class="bi bi-star rate-star" data-val="2"></i><i class="bi bi-star rate-star" data-val="3"></i><i class="bi bi-star rate-star" data-val="4"></i><i class="bi bi-star rate-star" data-val="5"></i></div>',
      showCancelButton: true,
      confirmButtonText: 'Submit',
      cancelButtonText: 'Skip',
      confirmButtonColor: '#000',
      didOpen: () => {
        let stars = document.querySelectorAll('.rate-star');
        let rating = 0;
        stars.forEach(s => {
          s.addEventListener('click', (e) => {
            rating = parseInt(e.target.getAttribute('data-val'));
            stars.forEach(st => {
              if (parseInt(st.getAttribute('data-val')) <= rating) st.classList.replace('bi-star', 'bi-star-fill');
              else st.classList.replace('bi-star-fill', 'bi-star');
            });
          });
        });
      }
    }).then(() => location.reload());
  });
});

function copyQrLink(path) {
  if (!path) return;
  var url = window.location.origin + path;
  navigator.clipboard.writeText(url).then(() => alert('QR link copied to clipboard!'));
}
```

---

## 📦 How to Deploy

1. **Run Migrations:**
   ```bash
   dotnet ef database update
   ```

2. **Update Views:**
   - Copy the HTML snippets above into `EditProfile.cshtml` and `Dashboard.cshtml`

3. **Test Flow:**
   - **Driver:** Edit profile → enter UPI ID (e.g., `driver@upi`) → save → QR auto-generates
   - **Passenger:** Book ride → driver accepts → driver completes ride → passenger sees payment modal → choose Cash or UPI → if UPI, scan QR → confirm → rating modal

---

## 🎯 Payment Method Breakdown

- **Cash** — Passenger selects "Cash" button, confirms. Payment record created with `PaymentMethod = "Cash"`, `Status = "Paid"`.
  
- **UPI** — Passenger selects "UPI" button → QR code + UPI ID shown → passenger scans with any UPI app (GPay, PhonePe, Paytm) → completes payment outside the app → enters optional transaction reference → confirms. Payment record created with `PaymentMethod = "UPI"`, `TransactionReference = <ref>`, `Status = "Paid"`.

**QR Copy Link** — Both driver and passenger can copy the QR image URL to share via WhatsApp or other channels.

---

## ✨ What's Next?

- **Rating System** — Currently cosmetic. Add `DriverRating` table + persist ratings.
- **Payment Gateway Integration** — Integrate Razorpay/Stripe for in-app card payments (requires merchant account + API keys).
- **Admin Dashboard** — View all payments, filter by status, export CSV.
- **SMS/WhatsApp** — Send payment receipt via Twilio/WhatsApp Business API.
