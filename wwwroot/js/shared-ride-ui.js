/**
 * shared-ride-ui.js
 * Animated fare reduction/restoration + shared-ride panel helpers.
 * Uses requestAnimationFrame (~1000ms). Reuses existing dashboard DOM hooks.
 */
(function (window) {
  'use strict';

  function parseMoney(v) {
    if (v == null) return 0;
    if (typeof v === 'number') return v;
    return parseFloat(String(v).replace(/[^\d.-]/g, '')) || 0;
  }

  /**
   * Animate a fare number from → to over ~durationMs.
   * el: element whose textContent is updated (e.g. span.ride-fare or #liveFare)
   */
  function animateFare(el, fromValue, toValue, durationMs, onDone) {
    if (!el) { if (onDone) onDone(); return; }
    var from = parseMoney(fromValue);
    var to = parseMoney(toValue);
    var duration = durationMs || 1000;
    var start = null;

    function frame(ts) {
      if (start == null) start = ts;
      var t = Math.min(1, (ts - start) / duration);
      // ease-out cubic
      var eased = 1 - Math.pow(1 - t, 3);
      var val = from + (to - from) * eased;
      el.textContent = val.toFixed(0);
      if (t < 1) {
        requestAnimationFrame(frame);
      } else {
        el.textContent = to.toFixed(to % 1 === 0 ? 0 : 2);
        if (onDone) onDone();
      }
    }
    requestAnimationFrame(frame);
  }

  function showSharedBanner(title, subtitle, kind) {
    var existing = document.getElementById('sharedRideBanner');
    if (existing) existing.remove();

    var banner = document.createElement('div');
    banner.id = 'sharedRideBanner';
    banner.className = 'alert alert-' + (kind === 'danger' ? 'warning' : 'success') +
      ' alert-dismissible fade show position-fixed';
    banner.style.cssText = 'top:80px;right:20px;z-index:1060;max-width:420px;box-shadow:0 8px 24px rgba(0,0,0,.15)';
    banner.innerHTML =
      '<strong>' + title + '</strong>' +
      (subtitle ? '<br><span>' + subtitle + '</span>' : '') +
      '<button type="button" class="btn-close" data-bs-dismiss="alert"></button>';
    document.body.appendChild(banner);
    setTimeout(function () {
      if (banner.parentNode) banner.remove();
    }, 6000);
  }

  function updateSharedPanel(data) {
    var panel = document.getElementById('sharedRidePanel');
    if (!panel) return;

    var activated = !!(data.sharedActivated || data.passengerCount > 1);
    panel.style.display = activated || data.fareRestored ? 'block' : panel.style.display;

    var countEl = document.getElementById('sharedPassengerCount');
    if (countEl && data.passengerCount != null)
      countEl.textContent = String(data.passengerCount);

    var savEl = document.getElementById('sharedSavingsAmount');
    if (savEl && data.savings != null)
      savEl.textContent = '₹' + parseMoney(data.savings).toFixed(0);

    var fareEl = document.getElementById('liveSharedFare');
    if (fareEl && (data.currentFare != null || data.newFare != null)) {
      var from = data.oldFare != null ? data.oldFare : fareEl.textContent;
      var to = data.currentFare != null ? data.currentFare : data.newFare;
      animateFare(fareEl, from, to, 1000);
    }

    var statusEl = document.getElementById('sharedRideStatus');
    if (statusEl) {
      if (data.fareRestored)
        statusEl.textContent = 'Shared Ride Cancelled — Fare Restored';
      else if (activated)
        statusEl.textContent = '🎉 Shared Ride Activated';
    }
  }

  function handleFareUpdatedPayload(fareData) {
    if (!fareData) return;

    var tripId = fareData.tripId;
    var newFare = parseMoney(fareData.currentFare != null ? fareData.currentFare : fareData.newFare);
    var oldFare = parseMoney(fareData.oldFare != null ? fareData.oldFare : fareData.originalFare);

    // List row
    if (tripId) {
      var row = document.querySelector('[data-trip-id="' + tripId + '"]');
      if (row) {
        var fareSpan = row.querySelector('.ride-fare');
        if (fareSpan) {
          var from = fareSpan.textContent;
          animateFare(fareSpan, from, newFare, 1000);
        }
      }
    }

    // Live panel
    updateSharedPanel(fareData);

    if (fareData.fareRestored || (oldFare && newFare > oldFare)) {
      showSharedBanner('Shared Ride Cancelled', 'Fare Restored', 'danger');
      // Animate restoration if we have both ends
      var live = document.getElementById('liveSharedFare');
      if (live && oldFare && newFare)
        animateFare(live, Math.min(oldFare, newFare), Math.max(oldFare, newFare), 1000);
    } else if (fareData.sharedActivated || (oldFare && newFare < oldFare)) {
      var saved = fareData.savings != null
        ? parseMoney(fareData.savings)
        : Math.max(0, oldFare - newFare);
      showSharedBanner('🎉 Shared Ride Activated',
        saved > 0 ? 'You Saved ₹' + saved.toFixed(0) : (fareData.message || ''), 'success');
    }
  }

  window.SmartRideSharedUI = {
    animateFare: animateFare,
    showSharedBanner: showSharedBanner,
    updateSharedPanel: updateSharedPanel,
    handleFareUpdated: handleFareUpdatedPayload,
    parseMoney: parseMoney
  };
})(window);
