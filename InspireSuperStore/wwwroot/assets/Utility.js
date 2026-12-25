const encryptionKey = "9AB9>'q}i(3|7hQ0Z*Ph0r0PF>U1QU";

// Generate a key using SHA-256
function generateKey(key) {
    const hash = CryptoJS.SHA256(key);
    return CryptoJS.enc.Hex.parse(hash.toString()); // 32-byte key for AES-256
}
function hashPassword(password) {
    return CryptoJS.SHA256(password).toString(CryptoJS.enc.Hex);
}
// Encrypt a plaintext string


function encryptwithHash(plainText) {
    if (!plainText) {
        return '';
    }

    const hashedPlainText = hashPassword(plainText);
    const iv = CryptoJS.lib.WordArray.random(16);
    const key = generateKey(encryptionKey);

    const encrypted = CryptoJS.AES.encrypt(hashedPlainText, key, {
        iv: iv,
        mode: CryptoJS.mode.CBC,
        padding: CryptoJS.pad.Pkcs7
    });

    const encryptedData = iv.concat(encrypted.ciphertext);

    return CryptoJS.enc.Base64.stringify(encryptedData);

}


function encrypt(plainText) {
    if (!plainText) {
        return '';
    }

    // Generate a random 16-byte IV
    const iv = CryptoJS.lib.WordArray.random(16);
    const key = generateKey(encryptionKey);

    // Encrypt the plaintext
    const encrypted = CryptoJS.AES.encrypt(plainText, key, {
        iv: iv,
        mode: CryptoJS.mode.CBC,
        padding: CryptoJS.pad.Pkcs7
    });

    // Combine IV and ciphertext (prepend IV to the ciphertext)
    const encryptedData = iv.concat(encrypted.ciphertext);

    // Return base64-encoded result
    return CryptoJS.enc.Base64.stringify(encryptedData);
}



// Decrypt an encrypted string
function decrypt(cipherText) {
    if (!cipherText) {
        return '';
    }

    // Decode the Base64 input
    const cipherBytes = CryptoJS.enc.Base64.parse(cipherText);

    // Extract the IV (first 16 bytes)
    const iv = CryptoJS.lib.WordArray.create(cipherBytes.words.slice(0, 4), 16);

    // Extract the ciphertext (remaining bytes)
    const encryptedData = CryptoJS.lib.WordArray.create(cipherBytes.words.slice(4));

    // Generate the key
    const key = generateKey(encryptionKey);

    // Decrypt the data
    const decrypted = CryptoJS.AES.decrypt(
        { ciphertext: encryptedData },
        key,
        {
            iv: iv,
            mode: CryptoJS.mode.CBC,
            padding: CryptoJS.pad.Pkcs7
        }
    );

    // Convert decrypted data to a string
    return decrypted.toString(CryptoJS.enc.Utf8);
}

/**
 * Idle Auto-Logout Timer Configuration:
 * ---------------------------------------------------------------------------
 * The timer checks for user activity (mouse movement, keypress, scroll) every 
 * 200 milliseconds and increments the 'idleTime' counter.
 * 
 * To change the total inactivity timeout duration, adjust the threshold value 
 * (currently set to 4500):
 * 
 * Formula: (Desired Minutes * 60 * 1000) / Interval Milliseconds = Threshold
 * 
 * Examples:
 *   - 5 Minutes  = (5 * 60 * 1000) / 200 = 1500
 *   - 10 Minutes = (10 * 60 * 1000) / 200 = 3000
 *   - 15 Minutes = (15 * 60 * 1000) / 200 = 4500 (Current Default)
 *   - 30 Minutes = (30 * 60 * 1000) / 200 = 9000
 * ---------------------------------------------------------------------------
 */
var idleTime = 0;
$(document).ready(function () {
    $(document).on('mousemove keydown scroll', function () {
        idleTime = 0;
    });
    var idleInterval = setInterval(async function () {
        idleTime++;
        if (idleTime >= 4500) {
            clearInterval(idleInterval);
            $.get('/Account/LogOut', function (response) {
            }).fail(function () {
            });
            await bootboxAlertAsync("Account Signed Out!", "Your application was found idle and was signed out automatically to prevent unauthorized access.<br/><br/>Please login again to continue.");
            var pathQuery = window.location.pathname + window.location.search;
            clearInterval(idleInterval);
            window.location.href = '/Account/LogOut?returnUrl=' + encodeURIComponent(pathQuery);
        }
    }, 200);


});


function bootboxAlertAsync(title, message) {
    return new Promise((resolve) => {
        bootbox.alert({
            title: title,
            message: message,
            callback: function () {
                resolve();
            }
        });
    });
}




const Utility = {








    confirmBootBox: function (message) {
        debugger
        return new Promise(function (resolve, reject) {
            bootbox.confirm({
                title: 'Confirm',
                message: message,
                buttons: {
                    confirm: {
                        label: 'Yes',
                        className: 'btn-success'
                    },
                    cancel: {
                        label: 'No',
                        className: 'btn-danger'
                    }
                },
                callback: function (result) {
                    resolve(result);
                }
            });
        });
       
    },







    /**
     * Validate a form and all its inputs.
     * @param {string} formSelector - The CSS selector for the form to validate.
     */
    validateFormAndInputs: function (formSelector) {
        
        const form = document.querySelector(formSelector);
        if (!form) {
            console.error('Form not found:', formSelector);
            return false; // Return false if the form is not found
        }
        

        // Validate inputs on input event (real-time feedback)
        form.querySelectorAll('input, select, textarea').forEach(input => {
            
            input.addEventListener('input', function () {
                if (input.checkValidity()) {
                    input.classList.remove('is-invalid');
                    input.classList.add('is-valid');
                } else {
                    input.classList.remove('is-valid');
                    input.classList.add('is-invalid');
                }
            });
        });

        // Validate form on submit event
        form.addEventListener('submit', function (event) {
            if (!form.checkValidity()) {
                event.preventDefault();
                event.stopPropagation();
                form.classList.add('was-validated');
                return false; // Prevent form submission if invalid
            }

            form.classList.add('was-validated');
            return true; // Allow form submission if valid
        });

        // Function to manually trigger validation and return result
        return function validate() {
            const allValid = [...form.querySelectorAll('input, select, textarea')].every(input => input.checkValidity());

            // Add validation classes to inputs
            form.querySelectorAll('input, select, textarea').forEach(input => {
                if (input.checkValidity()) {
                    input.classList.remove('is-invalid');
                    input.classList.add('is-valid');
                } else {
                    input.classList.remove('is-valid');
                    input.classList.add('is-invalid');
                }
            });

            return allValid;
        };
    },
    SpinnerMessage: function (targetId, message) {
        
        const targetElement = document.getElementById(targetId);
        
        if (targetElement) {
            // Ensure the target element is relatively positioned for overlay
            targetElement.style.position = 'relative';

            // Create the overlay container
            const overlay = document.createElement('div');
            overlay.style.position = 'absolute';
            overlay.style.top = '0';
            overlay.style.left = '0';
            overlay.style.width = '100%';
            overlay.style.height = '100%';
            overlay.style.backgroundColor = 'rgba(0, 0, 0, 0.4)'; // Dark gray with 40% transparency
            overlay.style.display = 'flex';
            overlay.style.flexDirection = 'column'; // Arrange spinner and message vertically
            overlay.style.alignItems = 'center';
            overlay.style.justifyContent = 'center';
            overlay.style.zIndex = '9999'; // Ensure it overlays on top

            // Create the spinner element
            const spinner = document.createElement('i');
            spinner.className = 'icon-spinner6 spinner'; // Add spinner classes
            spinner.style.fontSize = '24px'; // Optional: Adjust spinner size

            // Create the message element
            const messageElement = document.createElement('div');
            messageElement.textContent = message || 'Loading...'; // Use custom message or default
            messageElement.style.marginTop = '10px'; // Space between spinner and message
            messageElement.style.color = '#fff'; // White text for visibility
            messageElement.style.fontSize = '16px'; // Optional: Adjust text size

            // Append spinner and message to the overlay
            overlay.appendChild(spinner);
            overlay.appendChild(messageElement);

            // Append the overlay to the target element
            targetElement.appendChild(overlay);
        } else {
            console.error(`Element with ID "${targetId}" not found.`);
        }
    },

    StopSpinnerMessage: function (targetId) {
        ;
        const targetElement = document.getElementById(targetId);

        if (targetElement) {
            // Find the overlay within the target element
            const overlay = targetElement.querySelector('div[style*="position: absolute"]');

            if (overlay) {
                // Remove the overlay
                targetElement.removeChild(overlay);
            } else {
                console.error('No overlay found to remove.');
            }
        } else {
            console.error(`Element with ID "${targetId}" not found.`);
        }
    }
    ,

    SpinnerMessageParent: function (targetId, message) {
        ;
        const targetElement = document.getElementById(targetId);

        if (targetElement) {
            // Find the closest parent with class 'card'
            const parentCard = targetElement.closest('.card');

            if (parentCard) {
                // Ensure the parent element is relatively positioned for overlay
                parentCard.style.position = 'relative';

                // Create the overlay container
                const overlay = document.createElement('div');
                overlay.style.position = 'absolute';
                overlay.style.top = '0';
                overlay.style.left = '0';
                overlay.style.width = '100%';
                overlay.style.height = '100%';
                overlay.style.backgroundColor = 'rgba(0, 0, 0, 0.4)'; // Dark gray with 40% transparency
                overlay.style.display = 'flex';
                overlay.style.flexDirection = 'column'; // Arrange spinner and message vertically
                overlay.style.alignItems = 'center';
                overlay.style.justifyContent = 'center';
                overlay.style.zIndex = '9999'; // Ensure it overlays on top

                // Create the spinner element
                const spinner = document.createElement('i');
                spinner.className = 'icon-spinner6 spinner'; // Add spinner classes
                spinner.style.fontSize = '24px'; // Optional: Adjust spinner size

                // Create the message element
                const messageElement = document.createElement('div');
                messageElement.textContent = message || 'Loading...'; // Use custom message or default
                messageElement.style.marginTop = '10px'; // Space between spinner and message
                messageElement.style.color = '#fff'; // White text for visibility
                messageElement.style.fontSize = '16px'; // Optional: Adjust text size

                // Append spinner and message to the overlay
                overlay.appendChild(spinner);
                overlay.appendChild(messageElement);

                // Append the overlay to the parent card
                parentCard.appendChild(overlay);
            } else {
                console.error(`Parent element with class "card" not found for ID "${targetId}".`);
            }
        } else {
            console.error(`Element with ID "${targetId}" not found.`);
        }
    },
    StopSpinnerMessageParent: function (targetId) {
        ;
        const targetElement = document.getElementById(targetId);

        if (targetElement) {
            // Find the closest parent with class 'card'
            const parentCard = targetElement.closest('.card');

            if (parentCard) {
                // Find the overlay within the parent card
                const overlay = parentCard.querySelector('div[style*="position: absolute"]');

                if (overlay) {
                    // Remove the overlay
                    parentCard.removeChild(overlay);
                } else {
                    console.error('No overlay found to remove.');
                }
            } else {
                console.error(`Parent element with class "card" not found for ID "${targetId}".`);
            }
        } else {
            console.error(`Element with ID "${targetId}" not found.`);
        }
    },


    /**
  * Display a notification.
  * @param {string} message - The message to display in the notification.
  */
    successMessage: function (message) {
        new Noty({
            theme: ' alert alert-success alert-styled-left p-0 bg-white',
            text: message,
            type: 'success',
            progressBar: false,
            closeWith: ['button']
        }).show();
    },

    failMessage: function (message) {
        new Noty({
            theme: ' alert alert-danger alert-styled-left p-0 bg-white',
            text: message,
            type: 'success',
            progressBar: false,
            closeWith: ['button']
        }).show();
    },

    infoMessage: function (message) {
        new Noty({
            theme: ' alert alert-primary alert-styled-left p-0 bg-white',
            text: message,
            type: 'success',
            progressBar: false,
            closeWith: ['button']
        }).show();
    },

    validateNumericValue: function validateFloatInput(input, decimalPlaces) {

        let value = input.value.trim();

        // remove everything except digits, dot, minus
        value = value.replace(/[^0-9.-]/g, '');

        let floatValue = parseFloat(value);
        if (isNaN(floatValue)) {
            floatValue = 0;
        }

        // format the number using Intl
        let formatted = new Intl.NumberFormat('en-US', {
            minimumFractionDigits: decimalPlaces,
            maximumFractionDigits: decimalPlaces
        }).format(floatValue);

        input.value = formatted;
        return formatted;
    },

    validateAlphaNumeric: function validateAlphaNumericInput(input) {
        // Remove all characters except alphanumeric, dash (`-`), and dot (`.`)
        input.value = input.value.replace(/[^a-zA-Z0-9.-]/g, '');
    },

    startSpinner: function startSpinner(element, message) {
        var block = $(element); // Get the target element
        $(block).block({
            message: `<span class="font-weight-semibold"><i class="icon-spinner4 spinner mr-2"></i>&nbsp; ${message}</span>`,
            overlayCSS: {
                backgroundColor: '#fff',
                opacity: 0.8,
                cursor: 'wait'
            },
            css: {
                border: 0,
                padding: 0,
                backgroundColor: 'transparent'
            }
        });
    },

    stopSpinner: function stopSpinner(element) {
        var block = $(element); // Get the target element
        $(block).unblock(); // Unblock the element
    },

    RequestCustomDataAjax: async function (data) {
        try {
            debugger;
            const response = await $.ajax({
                url: data.url,
                data: data.data,
                type: data.type || 'POST',
                contentType: data.contentType !== undefined ? data.contentType : 'application/x-www-form-urlencoded; charset=UTF-8',
                dataType: data.dataType || 'json'
            });
            return response;
        } catch (error) {
            console.error("AJAX error:", error);
            return null;
        }
    },
    RequestDataAjax: async function (data) {
        try {
            debugger;
            const response = await $.ajax({
                url: data.url,
                data: data.data,
                type: 'POST'
            });
            return response;
        } catch (error) {

            console.error("AJAX error:", error);
            return null;
        }
    },

    RequestFileAjax: async function (data) {
        try {
            const response = await $.ajax({
                url: data.url,
                data: data.data, // should be FormData
                type: data.type || 'POST',
                contentType: false,
                processData: false,
                cache: false
            });
            return response;
        } catch (error) {
            console.error("File Upload AJAX error:", error);
            return null;
        }
    }
    ,
    RequestAjax: async function (url) {
        try {
            const response = await $.ajax({
                url: url,
                type: 'POST'
            });
            return response;
        } catch (error) {
            console.error("AJAX error:", error);
            return null;
        }
    },
    RequestGetAjax: async function (url, data = null) {
        try {
            const response = await $.ajax({
                url: url,
                type: 'GET',
                data: data || undefined
            });
            return response;
        } catch (error) {
            console.error("AJAX GET error:", error);
            return null;
        }
    }

};
