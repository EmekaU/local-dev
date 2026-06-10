-- Test schema — applied automatically on `localdev up`
CREATE TABLE IF NOT EXISTS flights (
    id INT AUTO_INCREMENT PRIMARY KEY,
    origin VARCHAR(10) NOT NULL,
    destination VARCHAR(10) NOT NULL,
    departure DATETIME NOT NULL
);

INSERT INTO flights (origin, destination, departure) VALUES
    ('JFK', 'LAX', '2026-07-01 08:00:00'),
    ('SFO', 'ORD', '2026-07-01 09:00:00'),
    ('DFW', 'MIA', '2026-07-01 10:00:00');
