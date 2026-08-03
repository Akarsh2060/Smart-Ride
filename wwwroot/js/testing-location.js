/**
 * testing-location.js  — SmartRide dev-only GPS override layer
 *
 * Exposes a global `SmartRideLocation` object whose `getCurrentPosition` and
 * `watchPosition` methods have IDENTICAL signatures to `navigator.geolocation`
 * so every existing call site is swapped with a pure find/replace:
 *
 *   navigator.geolocation.getCurrentPosition(  →  SmartRideLocation.getCurrentPosition(
 *   navigator.geolocation.watchPosition(        →  SmartRideLocation.watchPosition(
 *
 * Behaviour:
 *   • On first call the module fetches GET /api/testinglocation once and caches
 *     the result for the lifetime of the page.
 *   • If the server returns { active: true, latitude, longitude }, ALL position
 *     calls return those saved coordinates — real GPS is never queried.
 *   • If the server returns { active: false } (or the fetch fails), every call
 *     delegates straight through to the real navigator.geolocation.
 *
 * Also exposes:
 *   SmartRideLocation.isTestingActive()        — synchronous after first fetch
 *   SmartRideLocation.attachAutocomplete(inputEl, suggestionsEl, onSelect)
 *       — Nominatim autocomplete helper (same debounce / fetch pattern as the
 *         existing pickup/destination search in User/Dashboard.cshtml) so the
 *         two Profile pages share one implementation.
 */
(function (window) {
    'use strict';

    // ── Internal state ────────────────────────────────────────────────────────

    var _fetched  = false;   // true once the /api/testinglocation fetch has resolved
    var _active   = false;   // true when a testing override is saved server-side
    var _lat      = 0;
    var _lng      = 0;
    var _place    = '';
    var _fetchPromise = null; // single in-flight request so parallel callers share it

    // ── Fetch override from server (once per page load) ───────────────────────

    function _ensureFetched() {
        if (_fetchPromise) return _fetchPromise;
        _fetchPromise = fetch('/api/testinglocation', { credentials: 'same-origin' })
            .then(function (r) { return r.ok ? r.json() : { active: false }; })
            .then(function (data) {
                _fetched = true;
                _active  = !!data.active;
                if (_active) {
                    _lat   = data.latitude  || 0;
                    _lng   = data.longitude || 0;
                    _place = data.placeName || '';
                }
            })
            .catch(function () {
                // Network/auth error — behave as if no override is set
                _fetched = true;
                _active  = false;
            });
        return _fetchPromise;
    }

    // Kick off the fetch immediately so it is warm before the first geolocation call
    _ensureFetched();

    // ── Build a GeolocationPosition-like object ───────────────────────────────

    function _makePosition(lat, lng) {
        return {
            coords: {
                latitude:         lat,
                longitude:        lng,
                accuracy:         1,
                altitude:         null,
                altitudeAccuracy: null,
                heading:          null,
                speed:            null
            },
            timestamp: Date.now()
        };
    }

    // ── Public API ────────────────────────────────────────────────────────────

    var SmartRideLocation = {

        /**
         * Returns true when a testing location is active for this session.
         * Safe to call synchronously; returns false before the first fetch resolves.
         */
        isTestingActive: function () {
            return _active;
        },

        /**
         * Drop-in replacement for navigator.geolocation.getCurrentPosition.
         * Signature: (successCallback, errorCallback?, options?)
         */
        getCurrentPosition: function (success, error, options) {
            _ensureFetched().then(function () {
                if (_active) {
                    success(_makePosition(_lat, _lng));
                } else {
                    if (navigator.geolocation) {
                        navigator.geolocation.getCurrentPosition(success, error, options);
                    } else if (typeof error === 'function') {
                        error({ code: 2, message: 'Geolocation not supported.' });
                    }
                }
            });
        },

        /**
         * Drop-in replacement for navigator.geolocation.watchPosition.
         * When testing is active it fires once then returns a fake watch ID.
         * Signature: (successCallback, errorCallback?, options?) → watchId
         *
         * Returns a numeric watch ID.  Pass it to clearWatch() to stop.
         */
        watchPosition: function (success, error, options) {
            var watchId = Math.floor(Math.random() * 1e9);

            _ensureFetched().then(function () {
                if (_active) {
                    // Fire immediately and then on a 5-second interval so animation loops work
                    success(_makePosition(_lat, _lng));
                    var iv = setInterval(function () {
                        if (SmartRideLocation._watches[watchId] === undefined) {
                            clearInterval(iv);
                        } else {
                            success(_makePosition(_lat, _lng));
                        }
                    }, 5000);
                    SmartRideLocation._watches[watchId] = iv;
                } else {
                    if (navigator.geolocation) {
                        var realId = navigator.geolocation.watchPosition(success, error, options);
                        SmartRideLocation._watches[watchId] = realId;
                        SmartRideLocation._realWatches[watchId] = true;
                    } else if (typeof error === 'function') {
                        error({ code: 2, message: 'Geolocation not supported.' });
                    }
                }
            });

            return watchId;
        },

        /**
         * Drop-in replacement for navigator.geolocation.clearWatch.
         */
        clearWatch: function (watchId) {
            var handle = SmartRideLocation._watches[watchId];
            if (handle === undefined) return;
            if (SmartRideLocation._realWatches[watchId]) {
                navigator.geolocation && navigator.geolocation.clearWatch(handle);
            } else {
                clearInterval(handle);
            }
            delete SmartRideLocation._watches[watchId];
            delete SmartRideLocation._realWatches[watchId];
        },

        // Internal watch-id maps (not intended for external use)
        _watches:     {},
        _realWatches: {},

        /**
         * _applyOverride(lat, lng, placeName)
         * Updates the in-memory cache immediately so subsequent getCurrentPosition /
         * watchPosition calls return the new coords without a page reload.
         * Called by the Dashboard profile modal after a successful save.
         */
        _applyOverride: function (lat, lng, placeName) {
            _active = true;
            _lat    = lat;
            _lng    = lng;
            _place  = placeName || '';
            _fetched = true;
        },

        /**
         * _clearOverride()
         * Clears the in-memory cache so subsequent calls fall through to real GPS.
         */
        _clearOverride: function () {
            _active = false;
            _lat    = 0;
            _lng    = 0;
            _place  = '';
        },

        // ── Nominatim autocomplete helper ─────────────────────────────────────

        /**
         * attachAutocomplete(inputEl, suggestionsEl, onSelect)
         *
         * Attaches Nominatim-powered type-ahead to `inputEl`.  Suggestions appear
         * in `suggestionsEl` (a plain <div>).  When the user picks a suggestion,
         * `onSelect({ placeName, lat, lng })` is called.
         *
         * Matches the exact debounce / fetch / suggestion-list pattern used in
         * Views/User/Dashboard.cshtml and Views/Home/Index.cshtml.
         */
        attachAutocomplete: function (inputEl, suggestionsEl, onSelect) {
            var timer = null;

            inputEl.addEventListener('input', function () {
                var q = inputEl.value.trim();
                clearTimeout(timer);
                if (q.length < 2) {
                    suggestionsEl.classList.add('d-none');
                    return;
                }
                timer = setTimeout(function () {
                    fetch(
                        'https://nominatim.openstreetmap.org/search?format=json&q=' +
                        encodeURIComponent(q) + '&limit=6&addressdetails=1',
                        { headers: { 'Accept-Language': 'en' } }
                    )
                    .then(function (r) { return r.json(); })
                    .then(function (items) {
                        suggestionsEl.innerHTML = '';
                        if (!items || !items.length) {
                            suggestionsEl.classList.add('d-none');
                            return;
                        }
                        items.forEach(function (item) {
                            var addr   = item.address || {};
                            var name   = addr.road || addr.suburb || addr.neighbourhood || item.display_name.split(',')[0];
                            var city   = addr.city  || addr.town  || addr.village || addr.county || '';
                            var state  = addr.state || '';
                            var label  = name + (city ? ', ' + city : '') + (state ? ' · ' + state : '');
                            var div    = document.createElement('div');
                            div.className = 'sugg-item';
                            div.style.cssText = 'padding:10px 14px;cursor:pointer;font-size:.85rem;display:flex;align-items:center;gap:8px;border-bottom:1px solid #eee';
                            div.innerHTML = '<i class="bi bi-geo-alt"></i><span>' + _escHtml(label) + '</span>';
                            div.addEventListener('mousedown', function (e) {
                                // mousedown fires before blur so we can still read the suggestion
                                e.preventDefault();
                                suggestionsEl.classList.add('d-none');
                                inputEl.value = label;
                                onSelect({
                                    placeName: label,
                                    lat: parseFloat(item.lat),
                                    lng: parseFloat(item.lon)
                                });
                            });
                            suggestionsEl.appendChild(div);
                        });
                        suggestionsEl.classList.remove('d-none');
                    })
                    .catch(function () {
                        suggestionsEl.classList.add('d-none');
                    });
                }, 280);
            });

            inputEl.addEventListener('blur', function () {
                // Small delay so mousedown on a suggestion fires first
                setTimeout(function () { suggestionsEl.classList.add('d-none'); }, 200);
            });

            // Close on outside click
            document.addEventListener('click', function (e) {
                if (!inputEl.contains(e.target) && !suggestionsEl.contains(e.target)) {
                    suggestionsEl.classList.add('d-none');
                }
            });
        }
    };

    // ── Private helpers ───────────────────────────────────────────────────────

    function _escHtml(s) {
        return String(s)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;');
    }

    // ── Export ────────────────────────────────────────────────────────────────

    window.SmartRideLocation = SmartRideLocation;

}(window));
