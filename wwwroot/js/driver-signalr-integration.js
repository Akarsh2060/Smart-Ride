// Driver Dashboard SignalR Integration Example
// Add this script to your Driver Dashboard view

document.addEventListener('DOMContentLoaded', async function() {
    // Get driver ID from session or page data
    const driverId = getDriverIdFromSession();
    
    if (!driverId) {
        console.error('Driver ID not found');
        return;
    }

    // Initialize SignalR
    const connected = await smartRideSignalR.initialize();
    
    if (connected) {
        // Join driver groups
        await smartRideSignalR.joinDriverGroup(driverId);
        await smartRideSignalR.joinAllDrivers();
        
        console.log('Driver SignalR connected and joined groups');
    }

    // Override event handlers
    smartRideSignalR.onNewTripRequest = function(tripData) {
        console.log('New trip request received:', tripData);
        showNewTripNotification(tripData);
    };

    // Helper function to get driver ID from session
    function getDriverIdFromSession() {
        // This should be implemented based on how you store driver ID
        // For example, from a hidden field, data attribute, or cookie
        const driverIdElement = document.getElementById('driverId');
        if (driverIdElement) {
            return parseInt(driverIdElement.value);
        }
        
        // Or from session data passed to view
        const driverIdData = document.querySelector('[data-driver-id]');
        if (driverIdData) {
            return parseInt(driverIdData.getAttribute('data-driver-id'));
        }
        
        return null;
    }

    // Show new trip notification
    function showNewTripNotification(tripData) {
        // Create notification element
        const notification = document.createElement('div');
        notification.className = 'alert alert-info alert-dismissible fade show position-fixed';
        notification.style.cssText = 'top: 80px; right: 20px; z-index: 1050; max-width: 400px;';
        notification.innerHTML = `
            <strong>New Ride Request!</strong><br>
            Pickup: ${tripData.pickupLocation}<br>
            Destination: ${tripData.destination}<br>
            Fare: ${tripData.totalFare}<br>
            <button type="button" class="btn btn-success btn-sm mt-2 me-2" onclick="acceptTrip(${tripData.tripId})">Accept</button>
            <button type="button" class="btn btn-danger btn-sm mt-2" onclick="declineTrip(${tripData.tripId})">Decline</button>
            <button type="button" class="btn-close" data-bs-dismiss="alert"></button>
        `;
        
        document.body.appendChild(notification);
        
        // Auto-remove after 30 seconds
        setTimeout(() => {
            if (notification.parentNode) {
                notification.remove();
            }
        }, 30000);
    }

    // Accept trip via API
    window.acceptTrip = async function(tripId) {
        try {
            const response = await fetch(`/api/trips/${tripId}/accept`, {
                method: 'PATCH',
                headers: {
                    'Content-Type': 'application/json'
                },
                body: JSON.stringify({
                    driverId: driverId
                })
            });
            
            const result = await response.json();
            
            if (result.success) {
                console.log('Trip accepted successfully');
                // Refresh the page or update UI
                location.reload();
            } else {
                alert('Failed to accept trip: ' + result.message);
            }
        } catch (error) {
            console.error('Error accepting trip:', error);
            alert('Error accepting trip');
        }
    };

    // Decline trip via API
    window.declineTrip = async function(tripId) {
        try {
            const response = await fetch(`/api/trips/${tripId}/decline`, {
                method: 'PATCH',
                headers: {
                    'Content-Type': 'application/json'
                },
                body: JSON.stringify({
                    reason: 'Driver declined'
                })
            });
            
            const result = await response.json();
            
            if (result.success) {
                console.log('Trip declined successfully');
                // Remove notification
                const notifications = document.querySelectorAll('.alert');
                notifications.forEach(n => n.remove());
            } else {
                alert('Failed to decline trip: ' + result.message);
            }
        } catch (error) {
            console.error('Error declining trip:', error);
            alert('Error declining trip');
        }
    };

    // Clean up on page unload
    window.addEventListener('beforeunload', async function() {
        if (driverId) {
            await smartRideSignalR.leaveDriverGroup(driverId);
            await smartRideSignalR.leaveAllDrivers();
            await smartRideSignalR.stop();
        }
    });
});
