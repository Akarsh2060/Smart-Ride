// SignalR Client for SmartRide
class SmartRideSignalR {
    constructor() {
        this.connection = null;
        this.userId = null;
        this.driverId = null;
    }

    // Initialize SignalR connection
    async initialize() {
        this.connection = new signalR.HubConnectionBuilder()
            .withUrl("/tripHub")
            .withAutomaticReconnect()
            .configureLogging(signalR.LogLevel.Information)
            .build();

        // Set up event handlers
        this.setupEventHandlers();

        // Start connection
        try {
            await this.connection.start();
            console.log("SignalR Connected");
            return true;
        } catch (err) {
            console.error("SignalR Connection Error:", err);
            return false;
        }
    }

    // Set up event handlers for incoming messages
    setupEventHandlers() {
        // Driver events
        this.connection.on("NewTripRequest", (tripData) => {
            console.log("New Trip Request:", tripData);
            this.onNewTripRequest(tripData);
        });

        this.connection.on("JoinedDriverGroup", (driverId) => {
            console.log("Joined Driver Group:", driverId);
        });

        this.connection.on("JoinedAllDrivers", () => {
            console.log("Joined All Drivers Group");
        });

        // Passenger events
        this.connection.on("TripAccepted", (tripData) => {
            console.log("Trip Accepted:", tripData);
            this.onTripAccepted(tripData);
        });

        this.connection.on("TripRequestTaken", (data) => {
            console.log("Trip Request Taken:", data);
            if (typeof this.onTripRequestTaken === "function") this.onTripRequestTaken(data);
            document.dispatchEvent(new CustomEvent("TripRequestTaken", { detail: data }));
        });

        this.connection.on("OnlineDriverMoved", (data) => {
            if (typeof this.onOnlineDriverMoved === "function") this.onOnlineDriverMoved(data);
            document.dispatchEvent(new CustomEvent("OnlineDriverMoved", { detail: data }));
        });

        ["DriverOnline", "DriverOffline", "DriverLocationUpdated", "DriverRideStarted", "DriverRideCompleted", "NearbyDriversSnapshot"]
            .forEach((evt) => {
                this.connection.on(evt, (data) => {
                    if (typeof this["on" + evt] === "function") this["on" + evt](data);
                    document.dispatchEvent(new CustomEvent(evt, { detail: data }));
                });
            });

        this.connection.on("TripDeclined", (tripData) => {
            console.log("Trip Declined:", tripData);
            this.onTripDeclined(tripData);
        });

        this.connection.on("TripStatusUpdate", (tripData) => {
            console.log("Trip Status Update:", tripData);
            this.onTripStatusUpdate(tripData);
        });

        this.connection.on("DriverLocationUpdate", (locationData) => {
            console.log("Driver Location Update:", locationData);
            this.onDriverLocationUpdate(locationData);
        });

        this.connection.on("FareUpdated", (fareData) => {
            console.log("Fare Updated:", fareData);
            this.onFareUpdated(fareData);
        });

        this.connection.on("PaymentRequested", (paymentData) => {
            console.log("Payment Requested:", paymentData);
            this.onPaymentRequested(paymentData);
        });

        // Dynamic Shared Ride events (existing TripHub — no second hub)
        const sharedEvents = [
            "SharedRideMatched", "PassengerJoined", "PassengerCancelled",
            "RideLocked", "RouteUpdated", "SavingsUpdated",
            "PassengerLocationUpdated", "RideCompleted",
            "DriverNavigationUpdated", "PassengerCountUpdated",
            "TripCancelled", "PaymentConfirmed",
            "ReservationCreated", "ReservationCountdown", "ReservationConfirmed",
            "ReservationExpired", "ReservationCancelled", "PassengerReserved",
            "DriverReservationAccepted", "DriverReservationRejected",
            // Mid-ride shared ride events
            "SharedRideStopAdded", "SharedRideP2Verified", "SharedRidePassengerDropped",
            "SharedRideMidRideMatch"
        ];
        sharedEvents.forEach((evt) => {
            this.connection.on(evt, (data) => {
                console.log(evt + ":", data);
                // [DIAG-3] Log stops count on every shared event
                const stopsLen = (data && (data.stops || data.Stops)) ? (data.stops || data.Stops).length : (data && data.navigation ? ((data.navigation.stops||data.navigation.Stops||[]).length) : -1);
                console.log(`[DIAG-3] SignalR event=${evt} stops.length=${stopsLen}`);
                const handlerName = "on" + evt;
                if (typeof this[handlerName] === "function") this[handlerName](data);
                document.dispatchEvent(new CustomEvent(evt.charAt(0).toLowerCase() + evt.slice(1), { detail: data }));
                // Also dispatch canonical PascalCase custom events for dashboards
                document.dispatchEvent(new CustomEvent(evt, { detail: data }));
            });
        });

        this.connection.on("JoinedPassengerGroup", (userId) => {
            console.log("Joined Passenger Group:", userId);
        });

        // Connection events
        this.connection.onreconnecting((error) => {
            console.log("SignalR Reconnecting...", error);
        });

        this.connection.onreconnected((connectionId) => {
            console.log("SignalR Reconnected:", connectionId);
            // Re-join groups after reconnection
            if (this.userId) this.joinPassengerGroup(this.userId);
            if (this.driverId) {
                this.joinDriverGroup(this.driverId);
                this.joinAllDrivers();
            }
        });

        this.connection.onclose((error) => {
            console.log("SignalR Connection Closed:", error);
        });
    }

    // Driver methods
    async joinDriverGroup(driverId) {
        this.driverId = driverId;
        try {
            await this.connection.invoke("JoinDriverGroup", driverId);
        } catch (err) {
            console.error("Error joining driver group:", err);
        }
    }

    async leaveDriverGroup(driverId) {
        try {
            await this.connection.invoke("LeaveDriverGroup", driverId);
        } catch (err) {
            console.error("Error leaving driver group:", err);
        }
    }

    async joinAllDrivers() {
        try {
            await this.connection.invoke("JoinAllDriversGroup");
        } catch (err) {
            console.error("Error joining all drivers group:", err);
        }
    }

    async leaveAllDrivers() {
        try {
            await this.connection.invoke("LeaveAllDriversGroup");
        } catch (err) {
            console.error("Error leaving all drivers group:", err);
        }
    }

    // Passenger methods
    async joinPassengerGroup(userId) {
        this.userId = userId;
        try {
            await this.connection.invoke("JoinPassengerGroup", userId);
        } catch (err) {
            console.error("Error joining passenger group:", err);
        }
    }

    async leavePassengerGroup(userId) {
        try {
            await this.connection.invoke("LeavePassengerGroup", userId);
        } catch (err) {
            console.error("Error leaving passenger group:", err);
        }
    }

    // Driver sends location update
    async sendLocationUpdate(passengerId, latitude, longitude) {
        try {
            await this.connection.invoke("SendLocationUpdate", passengerId, { latitude, longitude });
        } catch (err) {
            console.error("Error sending location update:", err);
        }
    }

    // Event handler callbacks (to be overridden by implementing code)
    onNewTripRequest(tripData) {
        // Override this in your implementation
        console.log("Override onNewTripRequest to handle new trip requests");
    }

    onTripAccepted(tripData) {
        // Override this in your implementation
        console.log("Override onTripAccepted to handle trip acceptance");
    }

    onTripDeclined(tripData) {
        // Override this in your implementation
        console.log("Override onTripDeclined to handle trip decline");
    }

    onTripStatusUpdate(tripData) {
        // Override this in your implementation
        console.log("Override onTripStatusUpdate to handle status updates");
    }

    onDriverLocationUpdate(locationData) {
        // Override this in your implementation
        console.log("Override onDriverLocationUpdate to handle location updates");
    }

    onFareUpdated(fareData) {
        // Override this in your implementation
        console.log("Override onFareUpdated to handle fare updates");
    }

    onPaymentRequested(paymentData) {
        // Override this in your implementation
        console.log("Override onPaymentRequested to handle payment requests");
    }

    onSharedRideMatched(data) { console.log("Override onSharedRideMatched", data); }
    onPassengerJoined(data) { console.log("Override onPassengerJoined", data); }
    onPassengerCancelled(data) { console.log("Override onPassengerCancelled", data); }
    onRideLocked(data) { console.log("Override onRideLocked", data); }
    onRouteUpdated(data) { console.log("Override onRouteUpdated", data); }
    onSavingsUpdated(data) { console.log("Override onSavingsUpdated", data); }
    onPassengerLocationUpdated(data) { console.log("Override onPassengerLocationUpdated", data); }
    onRideCompleted(data) { console.log("Override onRideCompleted", data); }
    onDriverNavigationUpdated(data) { console.log("Override onDriverNavigationUpdated", data); }
    onPassengerCountUpdated(data) { console.log("Override onPassengerCountUpdated", data); }
    onTripCancelled(data) { console.log("Override onTripCancelled", data); }
    onPaymentConfirmed(data) { console.log("Override onPaymentConfirmed", data); }
    onReservationCreated(data) { console.log("Override onReservationCreated", data); }
    onReservationCountdown(data) { console.log("Override onReservationCountdown", data); }
    onReservationConfirmed(data) { console.log("Override onReservationConfirmed", data); }
    onReservationExpired(data) { console.log("Override onReservationExpired", data); }
    onReservationCancelled(data) { console.log("Override onReservationCancelled", data); }
    onPassengerReserved(data) { console.log("Override onPassengerReserved", data); }
    onDriverReservationAccepted(data) { console.log("Override onDriverReservationAccepted", data); }
    onDriverReservationRejected(data) { console.log("Override onDriverReservationRejected", data); }
    // Mid-ride shared events
    onSharedRideStopAdded(data) { console.log("Override onSharedRideStopAdded", data); }
    onSharedRideP2Verified(data) { console.log("Override onSharedRideP2Verified", data); }
    onSharedRidePassengerDropped(data) { console.log("Override onSharedRidePassengerDropped", data); }
    onSharedRideMidRideMatch(data) { console.log("Override onSharedRideMidRideMatch", data); }

    // Stop connection
    async stop() {
        if (this.connection) {
            try {
                await this.connection.stop();
                console.log("SignalR Connection Stopped");
            } catch (err) {
                console.error("Error stopping SignalR connection:", err);
            }
        }
    }
}

// Create global instance
const smartRideSignalR = new SmartRideSignalR();
